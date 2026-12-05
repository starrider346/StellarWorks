using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Resources;

namespace StellarWorks.Parts
{
    public sealed class ComponentConfiguration
    {
        public static ComponentConfiguration Empty { get; } = new(new JObject());
        private readonly JObject _values;

        internal ComponentConfiguration(JObject values) => _values = (JObject)values.DeepClone();

        public static ComponentConfiguration From<T>(T values) where T : class =>
            new(JsonData.ParseObject(JsonData.Encode(values)));

        internal static ComponentConfiguration Parse(string json) => new(JsonData.ParseObject(json));

        public bool Contains(string key) => _values.ContainsKey(key);

        public T Get<T>(string key, T defaultValue = default!) =>
            _values.TryGetValue(key, out var value) ? value.ToObject<T>(JsonData.Serializer())! : defaultValue;

        internal JObject ToJson() => (JObject)_values.DeepClone();
    }

    public sealed record ComponentSpec(ContentId Type, ComponentConfiguration Configuration);

    public enum ComponentRole { Authority, Visual }

    public sealed class ComponentOptions
    {
        public ComponentRole Role { get; init; }
        public bool Tick { get; init; }
        public int SchemaVersion { get; init; } = 1;
        public IReadOnlyCollection<ContentId> Requires { get; init; } = Array.Empty<ContentId>();
        public IReadOnlyCollection<ContentId> ConflictsWith { get; init; } = Array.Empty<ContentId>();
        public Action<ComponentConfiguration>? Validate { get; init; }
        internal Func<ComponentConfiguration, ResourcePortClaim[]>? ResourcePorts { get; init; }
        internal Func<ComponentConfiguration, IEnumerable<ContentId>>? ConfiguredRequires { get; init; }

        public Func<int, ComponentConfiguration, ComponentConfiguration>? UpgradeState { get; init; }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class PersistAttribute : Attribute
    {
        public PersistAttribute(string? key = null) => Key = key;
        internal string? Key { get; }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ReplicateAttribute : Attribute
    {
        public ReplicateAttribute(string? key = null) => Key = key;
        internal string? Key { get; }
    }

    public abstract class PartComponent
    {
        private PartContext? _part;
        private Action? _dirty;

        public PartContext Part => _part ?? throw new InvalidOperationException("The component is not attached.");
        internal PartContext? AttachedPart => _part;
        public ContentId ComponentType { get; private set; }

        protected void MarkStateDirty() => _dirty?.Invoke();

        public virtual void OnInitialize() { }
        public virtual void OnPlaced() { }
        public virtual void OnLoaded() { }
        public virtual void OnRemoved() { }
        public virtual void OnDestroyed() { }
        public virtual void OnServerTick(float deltaTime) { }
        public virtual void OnClientTick(float deltaTime) { }
        public virtual void OnReplicatedStateChanged() { }

        internal void Attach(PartContext part, ContentId id, Action dirty)
        {
            if (_part != null)
            {
                throw new InvalidOperationException("A component factory must return a fresh instance.");
            }
            _part = part;
            ComponentType = id;
            _dirty = dirty;
        }

        internal void Detach() => _dirty = null;
    }
}
