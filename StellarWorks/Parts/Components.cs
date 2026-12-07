using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Resources;

namespace StellarWorks.Parts
{
    /// <summary>Holds an immutable JSON object used for component options, metadata or migrated state.</summary>
    public sealed class ComponentConfiguration
    {
        /// <summary>Gets a configuration with no entries.</summary>
        public static ComponentConfiguration Empty { get; } = new(new JObject());
        private readonly JObject _values;

        internal ComponentConfiguration(JObject values) => _values = (JObject)values.DeepClone();

        /// <summary>Serializes an object into component configuration.</summary>
        /// <typeparam name="T">The type of the supplied object.</typeparam>
        /// <param name="values">The values to serialize as a JSON object.</param>
        /// <returns>A configuration containing the serialized properties.</returns>
        public static ComponentConfiguration From<T>(T values) where T : class =>
            new(JsonData.ParseObject(JsonData.Encode(values)));

        internal static ComponentConfiguration Parse(string json) => new(JsonData.ParseObject(json));

        /// <summary>Tests whether the configuration contains a key.</summary>
        /// <param name="key">The case-sensitive property name.</param>
        /// <returns><see langword="true"/> when the key exists, including keys with a JSON null value.</returns>
        public bool Contains(string key) => _values.ContainsKey(key);

        /// <summary>Reads and deserializes a configured value.</summary>
        /// <typeparam name="T">The requested value type.</typeparam>
        /// <param name="key">The case-sensitive property name.</param>
        /// <param name="defaultValue">The value to use when the key is absent.</param>
        /// <returns>The decoded value, or <paramref name="defaultValue"/> if the key is absent.</returns>
        public T Get<T>(string key, T defaultValue = default!) =>
            _values.TryGetValue(key, out var value) ? value.ToObject<T>(JsonData.Serializer())! : defaultValue;

        internal JObject ToJson() => (JObject)_values.DeepClone();
    }

    /// <summary>Associates a registered component type and configuration with a part definition.</summary>
    /// <param name="Type">The registered component ID.</param>
    /// <param name="Configuration">The configuration passed to the component factory.</param>
    public sealed record ComponentSpec(ContentId Type, ComponentConfiguration Configuration);

    /// <summary>Selects which instance of a part hosts a component.</summary>
    public enum ComponentRole
    {
        /// <summary>Runs with the authoritative simulation and can own saved or replicated state.</summary>
        Authority,

        /// <summary>Runs with a locally observed part and can read replicated state.</summary>
        Visual
    }

    /// <summary>Configures a registered component's lifecycle, dependencies and state schema.</summary>
    public sealed class ComponentOptions
    {
        /// <summary>Gets or sets the component role. The default is <see cref="ComponentRole.Authority"/>.</summary>
        public ComponentRole Role { get; init; }
        /// <summary>Gets or sets whether active instances receive tick callbacks for their role.</summary>
        public bool Tick { get; init; }
        /// <summary>Gets or sets the version of the persisted state format. Version numbers start at 1.</summary>
        public int SchemaVersion { get; init; } = 1;
        /// <summary>Gets or sets component IDs that must be present on the same part and have the same role. They initialize first.</summary>
        public IReadOnlyCollection<ContentId> Requires { get; init; } = Array.Empty<ContentId>();
        /// <summary>Gets or sets component IDs that cannot appear on the same part.</summary>
        public IReadOnlyCollection<ContentId> ConflictsWith { get; init; } = Array.Empty<ContentId>();
        /// <summary>Gets or sets a validation callback run when a part definition uses this component. Throw to reject its configuration.</summary>
        public Action<ComponentConfiguration>? Validate { get; init; }
        internal Func<ComponentConfiguration, ResourcePortClaim[]>? ResourcePorts { get; init; }
        internal Func<ComponentConfiguration, IEnumerable<ContentId>>? ConfiguredRequires { get; init; }

        /// <summary>Gets or sets a callback that converts state from the supplied version to the next version.</summary>
        /// <remarks>When loading older state, the framework calls this once per version until <see cref="SchemaVersion"/> is reached.</remarks>
        public Func<int, ComponentConfiguration, ComponentConfiguration>? UpgradeState { get; init; }
    }

    /// <summary>Marks a component property to be saved and restored with its authoritative part.</summary>
    /// <remarks>Use a non-indexed property with a public getter and a setter.</remarks>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class PersistAttribute : Attribute
    {
        /// <summary>Enables persistence with an optional custom state key.</summary>
        /// <param name="key">The saved field name. Omit to use the property name.</param>
        public PersistAttribute(string? key = null) => Key = key;
        internal string? Key { get; }
    }

    /// <summary>Marks a publicly readable component property for replication from the authority to visual instances.</summary>
    /// <remarks>Call <see cref="PartComponent.MarkStateDirty"/> after changes and read the transmitted value with <see cref="PartContext.Replicated{T}"/>.</remarks>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ReplicateAttribute : Attribute
    {
        /// <summary>Enables replication with an optional custom state key.</summary>
        /// <param name="key">The replicated field name. Omit to use the property name.</param>
        public ReplicateAttribute(string? key = null) => Key = key;
        internal string? Key { get; }
    }

    /// <summary>Provides lifecycle hooks and access to the part that hosts a custom component.</summary>
    public abstract class PartComponent
    {
        private PartContext? _part;
        private Action? _dirty;

        /// <summary>Gets the context of the part to which this component is attached.</summary>
        /// <exception cref="InvalidOperationException">The framework has not attached the component yet.</exception>
        public PartContext Part => _part ?? throw new InvalidOperationException("The component is not attached.");
        internal PartContext? AttachedPart => _part;
        /// <summary>Gets the registered ID of this component type after attachment.</summary>
        public ContentId ComponentType { get; private set; }

        /// <summary>Schedules replicated properties to be captured again after authoritative state changes.</summary>
        protected void MarkStateDirty() => _dirty?.Invoke();

        /// <summary>Runs after attachment and state restoration, before the part is active.</summary>
        public virtual void OnInitialize() { }
        /// <summary>Runs when a newly placed part becomes active.</summary>
        public virtual void OnPlaced() { }
        /// <summary>Runs when a restored or observed part becomes active.</summary>
        public virtual void OnLoaded() { }
        /// <summary>Runs when this component instance leaves the runtime. Release resources and subscriptions here.</summary>
        public virtual void OnRemoved() { }
        /// <summary>Runs when the part is destroyed, before <see cref="OnRemoved"/>.</summary>
        public virtual void OnDestroyed() { }
        /// <summary>Runs on the authority for an active component registered with ticking enabled.</summary>
        /// <param name="deltaTime">The time step in seconds.</param>
        public virtual void OnServerTick(float deltaTime) { }
        /// <summary>Runs on a visual part instance for an active component registered with ticking enabled.</summary>
        /// <param name="deltaTime">The time step in seconds.</param>
        public virtual void OnClientTick(float deltaTime) { }
        /// <summary>Runs on the visual instance when a replicated component state update changes the part's state.</summary>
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
