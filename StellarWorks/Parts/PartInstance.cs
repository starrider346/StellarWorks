using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using StellarWorks.Persistence;
using StellarWorks.Resources;

namespace StellarWorks.Parts
{
    /// <summary>Provides a component with its part's identity, geometry and runtime services.</summary>
    public sealed class PartContext
    {
        private readonly PartInstance _instance;
        internal PartContext(PartInstance instance) => _instance = instance;

        /// <summary>Gets the part's persistent identifier.</summary>
        public Guid Id => _instance.Id;
        /// <summary>Gets the persistent identifier of the part's current ship.</summary>
        public Guid ShipId => _instance.ShipId;
        /// <summary>Gets whether this part instance belongs to the authoritative simulation.</summary>
        public bool IsAuthoritative => _instance.Authority;
        /// <summary>Gets the registered definition of this part.</summary>
        public PartDefinition Definition => _instance.Definition;
        /// <summary>Gets the sockets in part-local coordinates with mounting offsets applied.</summary>
        public IReadOnlyList<PartSocket> Sockets => _instance.Geometry.Sockets;
        /// <summary>Gets the resource ports and connections available to this part.</summary>
        public PartResources Resources { get; internal set; } = PartResources.Empty;
        /// <summary>Gets the native inventory provided by this part, if available.</summary>
        public IInventory? Inventory { get; internal set; }
        /// <summary>Gets the Unity root transform of the visual instance, if available.</summary>
        public UnityEngine.Transform? VisualRoot { get; internal set; }
        /// <summary>Gets the current native ship and part indices, if the part has a native binding.</summary>
        public (uint ShipId, ushort PartId)? NativeAddress { get; internal set; }
        /// <summary>Gets whether the part has entered its active lifecycle and is still attached to the world.</summary>
        public bool IsActive => _instance.Active;
        internal WorldView? Session => _instance.Session;
        internal IPart? Entity { get; set; }

        /// <summary>Looks up an enabled component of the specified registered CLR type on this part instance.</summary>
        /// <typeparam name="T">The exact type used when registering the component.</typeparam>
        /// <returns>The enabled instance, or <see langword="null"/> if it is absent for this role or disabled.</returns>
        public T? GetComponent<T>() where T : PartComponent => _instance.Get<T>();

        /// <summary>Reads a value published by an authoritative component on this part.</summary>
        /// <typeparam name="T">The type to deserialize the value as.</typeparam>
        /// <param name="component">The ID of the component that owns the field.</param>
        /// <param name="key">The field name set by <see cref="ReplicateAttribute"/>.</param>
        /// <param name="defaultValue">The value to use until the field is available.</param>
        /// <returns>The replicated value or the supplied default if the field is absent.</returns>
        public T Replicated<T>(ContentId component, string key, T defaultValue = default!) =>
            _instance.ReadReplicated(component, key, defaultValue);

        internal void AssertResourceControl() => _instance.AssertResourceControl();
    }

    internal sealed record ReplicatedPart(Guid Id, Guid Ship, string Components);

    internal sealed class PartInstance
    {
        private readonly PartRuntime _runtime;
        private readonly Dictionary<Type, RuntimeComponent> _types = new();
        private readonly List<RuntimeComponent> _components = new();
        private readonly Dictionary<ContentId, ComponentRow> _stored;
        private JObject _replicated = new();
        private string _encodedReplication = "{}";
        private bool _replicationDirty = true;
        private bool _ended;

        internal PartInstance(PartRuntime runtime, ComponentRegistry registry, PartDefinition definition,
            PartGeometry geometry, Guid id, Guid shipId, uint group, bool authority,
            IEnumerable<ComponentRow> stored)
        {
            if (id == Guid.Empty || shipId == Guid.Empty)
            {
                throw new InvalidDataException($"Invalid persistent identity for '{definition.Id}'.");
            }

            _runtime = runtime;
            Id = id;
            ShipId = shipId;
            Group = group;
            Definition = definition;
            Geometry = geometry;
            Authority = authority;
            Context = new PartContext(this);
            _stored = stored.ToDictionary(row => row.Type);
            var role = authority ? ComponentRole.Authority : ComponentRole.Visual;
            try
            {
                foreach (var spec in definition.Components)
                {
                    var descriptor = registry.Resolve(spec.Type);
                    if (descriptor.Options.Role != role)
                    {
                        continue;
                    }
                    _stored.TryGetValue(spec.Type, out var saved);
                    var entry = new RuntimeComponent(this, descriptor, spec.Configuration, saved);
                    _components.Add(entry);
                    _types.Add(descriptor.Type, entry);
                    entry.Instance.OnInitialize();
                }
            }
            catch (Exception error)
            {
                End(destroyed: false);
                throw new InvalidOperationException($"Could not initialize a component for '{definition.Id}' ({id:N}).", error);
            }
        }

        internal Guid Id { get; }
        internal Guid ShipId { get; private set; }
        internal uint Group { get; private set; }
        internal bool Authority { get; }
        internal bool Active { get; private set; }
        internal PartDefinition Definition { get; }
        internal PartGeometry Geometry { get; }
        internal PartContext Context { get; }
        internal WorldView? Session => _runtime.Session;

        internal void Begin(bool loaded)
        {
            if (Active || _ended)
            {
                throw new InvalidOperationException("The component lifecycle is already active or closed.");
            }
            Active = true;
            _runtime.Add(this, _components);
            foreach (var component in _components)
            {
                if (!Active)
                {
                    break;
                }
                component.Invoke(loaded ? PartHook.Loaded : PartHook.Placed);
            }
        }

        internal void End(bool destroyed)
        {
            if (_ended)
            {
                return;
            }
            _ended = true;
            Active = false;
            _runtime.Remove(this, _components);
            if (destroyed)
            {
                for (var index = _components.Count - 1; index >= 0; index--)
                {
                    _components[index].Invoke(PartHook.Destroyed);
                }
            }
            for (var index = _components.Count - 1; index >= 0; index--)
            {
                var component = _components[index];
                component.Invoke(PartHook.Removed);
                component.Instance.Detach();
            }
            _components.Clear();
            _types.Clear();
            Context.VisualRoot = null;
            Context.Inventory = null;
            Context.NativeAddress = null;
        }

        internal void Move(Guid shipId, uint group)
        {
            if (Group == group && ShipId == shipId)
            {
                return;
            }
            if (Active)
            {
                _runtime.Remove(this, _components);
            }
            ShipId = shipId;
            Group = group;
            if (Active)
            {
                _runtime.Add(this, _components);
            }
            Dirty();
        }

        internal T? Get<T>() where T : PartComponent =>
            _types.TryGetValue(typeof(T), out var component) && component.Enabled ? (T)component.Instance : null;

        internal void AssertResourceControl()
        {
            if (!Authority || _ended)
            {
                throw new InvalidOperationException("Resource controls require a live authoritative part.");
            }
            _runtime.AssertResourceControl?.Invoke();
        }

        internal T ReadReplicated<T>(ContentId component, string key, T defaultValue)
        {
            if (Authority)
            {
                ReadFrame();
            }
            return _replicated[component.ToString()]?[key] is JToken value
                ? value.ToObject<T>(JsonData.Serializer())! : defaultValue;
        }

        internal IEnumerable<ComponentRow> Capture()
        {
            foreach (var component in _components)
            {
                if (component.Persistent() is { } state)
                {
                    _stored[state.Type] = state;
                }
            }
            return _stored.Values;
        }

        internal ReplicatedPart ReadFrame()
        {
            if (_replicationDirty)
            {
                var next = new JObject();
                foreach (var component in _components)
                {
                    if (component.Replication() is { } state)
                    {
                        next[component.Descriptor.Id.ToString()] = state;
                    }
                }

                _replicated = next;
                _encodedReplication = next.ToString(Formatting.None);
                _replicationDirty = false;
            }

            return new ReplicatedPart(Id, ShipId, _encodedReplication);
        }

        internal void ApplyFrame(ReplicatedPart frame)
        {
            if (Authority || frame.Id != Id || frame.Ship != ShipId)
            {
                throw new InvalidDataException("Invalid replicated part state.");
            }
            _replicated = JsonData.ParseObject(frame.Components);
            foreach (var component in _components)
            {
                component.Invoke(PartHook.Replicated);
            }
        }

        internal void Dirty()
        {
            _replicationDirty = true;
            if (Authority && Active)
            {
                _runtime.ReplicationChanged?.Invoke(this);
            }
        }

        internal enum PartHook { Loaded, Placed, Removed, Destroyed, Tick, Replicated }

        internal sealed class RuntimeComponent
        {
            private readonly PartInstance _part;
            private ComponentRow? _persistent;
            private JObject? _replicated;
            private JObject? _captured;
            private bool _networkDirty = true;

            internal RuntimeComponent(PartInstance part, ComponentDescriptor descriptor, ComponentConfiguration config, ComponentRow? saved)
            {
                _part = part;
                Descriptor = descriptor;
                Instance = descriptor.Factory(config);
                if (Instance == null || Instance.GetType() != descriptor.Type)
                {
                    throw new InvalidOperationException($"Component factory '{descriptor.Id}' returned an unexpected type.");
                }
                Instance.Attach(part.Context, descriptor.Id, MarkDirty);
                if (saved != null && descriptor.Persistent.Length > 0)
                {
                    Restore(saved);
                }
            }

            internal PartComponent Instance { get; }
            internal ComponentDescriptor Descriptor { get; }
            internal bool Enabled { get; private set; } = true;

            private void Restore(ComponentRow saved)
            {
                var descriptor = Descriptor;
                var schema = descriptor.Options.SchemaVersion;
                if (saved.Version > schema)
                {
                    throw new InvalidDataException($"Component '{descriptor.Id}' needs schema {saved.Version}; this mod supports {schema}.");
                }
                var config = ComponentConfiguration.Parse(saved.Payload);
                for (var version = saved.Version; version < schema; version++)
                {
                    var upgrade = descriptor.Options.UpgradeState ??
                        throw new InvalidDataException($"Component '{descriptor.Id}' has no migration from version {version}.");
                    config = upgrade(version, config) ?? throw new InvalidDataException($"Component migration for '{descriptor.Id}' returned null.");
                }

                var values = config.ToJson();
                var serializer = JsonData.Serializer();
                foreach (var property in descriptor.Persistent)
                {
                    if (values.TryGetValue(property.Key, out var token))
                    {
                        property.Write(Instance, token, serializer);
                    }
                }
            }

            private void MarkDirty()
            {
                if (Descriptor.Replicated.Length == 0)
                {
                    return;
                }
                _networkDirty = true;
                _part.Dirty();
            }

            internal ComponentRow? Persistent()
            {
                if (Descriptor.Persistent.Length == 0)
                {
                    return null;
                }
                var data = Capture(Descriptor.Persistent);
                if (_captured == null || !JToken.DeepEquals(_captured, data))
                {
                    _captured = data;
                    _persistent = new ComponentRow(_part.Id, Descriptor.Id,
                        Descriptor.Options.SchemaVersion, data.ToString(Formatting.None));
                }
                return _persistent;
            }

            internal JObject? Replication()
            {
                if (Descriptor.Replicated.Length == 0)
                {
                    return null;
                }
                if (_networkDirty)
                {
                    _replicated = Capture(Descriptor.Replicated);
                    _networkDirty = false;
                }
                return (JObject?)_replicated?.DeepClone();
            }

            private JObject Capture(PropertyBinding[] properties)
            {
                var result = new JObject();
                var serializer = JsonData.Serializer();
                foreach (var property in properties)
                {
                    result.Add(property.Key, property.Read(Instance, serializer));
                }
                return result;
            }

            internal void Tick(float deltaTime) => Invoke(PartHook.Tick, deltaTime);

            internal void Invoke(PartHook hook, float deltaTime = 0)
            {
                if (!Enabled && hook != PartHook.Removed)
                {
                    return;
                }
                try
                {
                    switch (hook)
                    {
                        case PartHook.Loaded:
                            Instance.OnLoaded();
                            break;
                        case PartHook.Placed:
                            Instance.OnPlaced();
                            break;
                        case PartHook.Removed:
                            Instance.OnRemoved();
                            break;
                        case PartHook.Destroyed:
                            Instance.OnDestroyed();
                            break;
                        case PartHook.Replicated:
                            Instance.OnReplicatedStateChanged();
                            break;
                        case PartHook.Tick:
                            if (_part.Authority)
                            {
                                Instance.OnServerTick(deltaTime);
                            }
                            else
                            {
                                Instance.OnClientTick(deltaTime);
                            }
                            break;
                    }
                }
                catch (Exception error)
                {
                    Enabled = false;
                    _part._runtime.Log($"Component '{Descriptor.Id}' on '{_part.Definition.Id}' ({_part.Id:N}) failed during {hook}: {error}");
                }
            }
        }
    }
}
