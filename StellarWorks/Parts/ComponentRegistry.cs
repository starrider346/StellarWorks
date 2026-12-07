using System.Linq.Expressions;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;

namespace StellarWorks.Parts
{
    /// <summary>Registers component types that part definitions can attach by ID.</summary>
    public sealed class ComponentRegistration
    {
        private readonly ComponentRegistry _registry;
        private readonly string _owner;

        internal ComponentRegistration(ComponentRegistry registry, string owner)
        {
            _registry = registry;
            _owner = owner;
        }

        /// <summary>Registers a component factory under this mod's namespace during initialization.</summary>
        /// <typeparam name="T">The concrete component type. Each CLR type can be registered once.</typeparam>
        /// <param name="name">The component's local ID.</param>
        /// <param name="factory">Creates a fresh instance of <typeparamref name="T"/> from the configuration attached to a part definition.</param>
        /// <param name="options">Lifecycle, dependency and state settings. Omit for an authority component with no tick callbacks.</param>
        /// <returns>The registered component ID.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException">The identifier, options or state properties are invalid.</exception>
        /// <exception cref="InvalidOperationException">Registration is closed or the ID or CLR type is already registered.</exception>
        public ContentId Register<T>(string name, Func<ComponentConfiguration, T> factory, ComponentOptions? options = null)
            where T : PartComponent =>
            _registry.Register(new ContentId(_owner, name), factory, options ?? new ComponentOptions());
    }

    internal sealed class ComponentRegistry
    {
        private readonly Dictionary<ContentId, ComponentDescriptor> _types = new();
        private readonly Dictionary<Type, ContentId> _ids = new();
        internal bool Frozen { get; set; }
        internal IReadOnlyList<ContentId> Ids => Array.AsReadOnly(_types.Keys.OrderBy(id => id).ToArray());

        internal ContentId Register<T>(ContentId id, Func<ComponentConfiguration, T> factory, ComponentOptions options)
            where T : PartComponent
        {
            if (Frozen)
            {
                throw new InvalidOperationException("Component registration has closed.");
            }
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }
            if (_types.ContainsKey(id) || _ids.ContainsKey(typeof(T)))
            {
                throw new InvalidOperationException($"Duplicate component identifier or CLR type for '{id}'.");
            }

            var descriptor = new ComponentDescriptor(id, typeof(T), config => factory(config), options);
            _types.Add(id, descriptor);
            _ids.Add(typeof(T), id);
            return id;
        }

        internal ContentId IdOf<T>() where T : PartComponent =>
            _ids.TryGetValue(typeof(T), out var id) ? id :
            throw new InvalidOperationException($"Component class '{typeof(T).Name}' has not been registered.");

        internal ComponentDescriptor Resolve(ContentId id) =>
            _types.TryGetValue(id, out var descriptor) ? descriptor :
            throw new InvalidOperationException($"Component type '{id}' has not been registered.");

        internal IReadOnlyList<ComponentSpec> Validate(ContentId part, IEnumerable<ComponentSpec> specs)
        {
            var pending = new Dictionary<ContentId, ComponentSpec>();
            foreach (var spec in specs)
            {
                if (!pending.TryAdd(spec.Type, spec))
                {
                    throw new InvalidOperationException($"Part '{part}' declares component '{spec.Type}' twice.");
                }
                var descriptor = Resolve(spec.Type);
                try
                {
                    descriptor.Options.Validate?.Invoke(spec.Configuration);
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException($"Part '{part}' rejected configuration for '{spec.Type}'.", error);
                }
            }

            var result = new List<ComponentSpec>(pending.Count);
            var visiting = new HashSet<ContentId>();
            var visited = new HashSet<ContentId>();
            foreach (var id in pending.Keys.OrderBy(id => id))
            {
                Visit(id);
            }
            return result.AsReadOnly();

            void Visit(ContentId id)
            {
                if (visited.Contains(id))
                {
                    return;
                }
                if (!visiting.Add(id))
                {
                    throw new InvalidOperationException($"Part '{part}' has a component dependency cycle through '{id}'.");
                }

                var type = Resolve(id);
                IEnumerable<ContentId> dependencies = type.Options.ConfiguredRequires == null ? type.Requires :
                    type.Requires.Concat(type.Options.ConfiguredRequires(pending[id].Configuration)).Distinct().OrderBy(dependency => dependency);
                foreach (var dependency in dependencies)
                {
                    if (!pending.ContainsKey(dependency))
                    {
                        throw new InvalidOperationException($"Part '{part}' requires '{dependency}' for '{id}'.");
                    }
                    if (Resolve(dependency).Options.Role != type.Options.Role)
                    {
                        throw new InvalidOperationException($"Part '{part}' has a dependency across component roles on '{dependency}'.");
                    }
                    Visit(dependency);
                }

                foreach (var conflict in type.ConflictsWith)
                {
                    if (pending.ContainsKey(conflict))
                    {
                        throw new InvalidOperationException($"Part '{part}' combines incompatible components '{id}' and '{conflict}'.");
                    }
                }

                visiting.Remove(id);
                visited.Add(id);
                result.Add(pending[id]);
            }
        }
    }

    internal sealed class ComponentDescriptor
    {
        internal ContentId Id { get; }
        internal Type Type { get; }
        internal Func<ComponentConfiguration, PartComponent> Factory { get; }
        internal ComponentOptions Options { get; }
        internal ContentId[] Requires { get; }
        internal ContentId[] ConflictsWith { get; }
        internal PropertyBinding[] Persistent { get; }
        internal PropertyBinding[] Replicated { get; }

        internal ComponentDescriptor(ContentId id, Type type, Func<ComponentConfiguration, PartComponent> factory,
            ComponentOptions options)
        {
            if (options.SchemaVersion < 1 || !Enum.IsDefined(typeof(ComponentRole), options.Role))
            {
                throw new ArgumentException($"Component '{id}' has invalid lifecycle or schema options.");
            }
            Id = id;
            Type = type;
            Factory = factory;
            Options = options;
            Requires = options.Requires.Distinct().OrderBy(x => x).ToArray();
            ConflictsWith = options.ConflictsWith.Distinct().ToArray();
            Persistent = PropertyBinding.Create(type, persist: true);
            Replicated = PropertyBinding.Create(type, persist: false);
            if (options.Role == ComponentRole.Visual && (Persistent.Length != 0 || Replicated.Length != 0))
            {
                throw new ArgumentException($"Visual component '{id}' declares authoritative state.");
            }
        }
    }

    internal sealed class PropertyBinding
    {
        private readonly Type _type;
        private readonly Func<PartComponent, object?> _get;
        private readonly Action<PartComponent, object?>? _set;

        internal string Key { get; }

        private PropertyBinding(PropertyInfo property, string key, bool persist)
        {
            Key = key;
            _type = property.PropertyType;
            if (string.IsNullOrWhiteSpace(key) || key.Length > 256 || property.GetIndexParameters().Length != 0 ||
                property.GetMethod?.IsPublic != true || (persist && property.SetMethod == null))
            {
                throw new ArgumentException($"Invalid component state property '{property.DeclaringType}.{property.Name}'.");
            }

            var component = Expression.Parameter(typeof(PartComponent));
            var access = Expression.Property(Expression.Convert(component, property.DeclaringType!), property);
            _get = Expression.Lambda<Func<PartComponent, object?>>(
                Expression.Convert(access, typeof(object)), component).Compile();
            if (persist)
            {
                var value = Expression.Parameter(typeof(object));
                _set = Expression.Lambda<Action<PartComponent, object?>>(
                    Expression.Assign(access, Expression.Convert(value, _type)), component, value).Compile();
            }
        }

        internal JToken Read(PartComponent component, JsonSerializer serializer)
        {
            var value = _get(component);
            return value == null ? JValue.CreateNull() : JToken.FromObject(value, serializer);
        }

        internal void Write(PartComponent component, JToken token, JsonSerializer serializer) =>
            _set!(component, token.ToObject(_type, serializer));

        internal static PropertyBinding[] Create(Type type, bool persist)
        {
            var fields = new SortedDictionary<string, PropertyBinding>(StringComparer.Ordinal);
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var p = persist ? property.GetCustomAttribute<PersistAttribute>(inherit: true) : null;
                var r = persist ? null : property.GetCustomAttribute<ReplicateAttribute>(inherit: true);
                if (p == null && r == null)
                {
                    continue;
                }
                var key = p?.Key ?? r?.Key ?? property.Name;
                if (!fields.TryAdd(key, new PropertyBinding(property, key, persist)))
                {
                    throw new ArgumentException($"Duplicate component state key '{key}' on '{type.FullName}'.");
                }
            }
            return fields.Values.ToArray();
        }
    }
}
