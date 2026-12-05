using System.Collections.ObjectModel;
using StellarWorks.API;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public static class ResourceComponentIds
    {
        public static readonly ContentId PowerProducer = new("stellarworks", "power_producer");
        public static readonly ContentId PowerConsumer = new("stellarworks", "power_consumer");
        public static readonly ContentId PowerStorage = new("stellarworks", "power_storage");
        public static readonly ContentId FluidStorage = new("stellarworks", "fluid_storage");
        public static readonly ContentId FluidProducer = new("stellarworks", "fluid_producer");
        public static readonly ContentId FluidConsumer = new("stellarworks", "fluid_consumer");
        public static readonly ContentId FluidPump = new("stellarworks", "fluid_pump");
        public static readonly ContentId SignalInput = new("stellarworks", "signal_input");
        public static readonly ContentId SignalOutput = new("stellarworks", "signal_output");
        public static readonly ContentId SignalGate = new("stellarworks", "signal_gate");
        public static readonly ContentId ThrustOutput = new("stellarworks", "thrust_output");
    }

    public abstract class ResourcePortComponent : PartComponent
    {
        protected ResourcePortComponent(string socketId) => SocketId = socketId;

        public string SocketId { get; }
        public IResourcePort? Port => AttachedPart?.Resources.GetPort(SocketId);
    }

    public abstract class ResourceComponent : ResourcePortComponent
    {
        private bool _enabled;

        protected ResourceComponent(string socketId, bool enabled) : base(socketId) => _enabled = enabled;

        [Persist("enabled"), Replicate("enabled")]
        public bool Enabled
        {
            get => _enabled;
            set => SetControl(ref _enabled, value);
        }

        internal bool IsEnabledForSimulation => Enabled && (AttachedPart?.GetComponent<SignalGate>()?.Allows(ComponentType) ?? true);

        protected void SetControl<T>(ref T field, T value) where T : IEquatable<T>
        {
            AttachedPart?.AssertResourceControl();
            if (field.Equals(value))
            {
                return;
            }
            field = value;
            MarkStateDirty();
        }
    }

    internal readonly record struct ResourcePortClaim(string Id, SocketKind Kind, PortDirection Direction);

    internal static class ResourceDefinitions
    {
        internal const float MaximumWatts = 1_000_000_000f;
        internal const double MaximumJoules = 1_000_000_000_000_000d;

        internal static void Register(ComponentRegistry registry)
        {
            registry.Register(ResourceComponentIds.PowerProducer, config => new PowerProducer(config),
                SingleSocket(SocketKind.Power, PortDirection.Output, config => _ = new PowerProducer(config)));
            registry.Register(ResourceComponentIds.PowerConsumer, config => new PowerConsumer(config),
                SingleSocket(SocketKind.Power, PortDirection.Input, config => _ = new PowerConsumer(config)));
            registry.Register(ResourceComponentIds.PowerStorage, config => new PowerStorage(config),
                SingleSocket(SocketKind.Power, PortDirection.Bidirectional, config => _ = new PowerStorage(config)));
            registry.Register(ResourceComponentIds.FluidStorage, config => new FluidStorage(config),
                SingleSocket(SocketKind.Fluid, PortDirection.Bidirectional, config => _ = new FluidStorage(config)));
            registry.Register(ResourceComponentIds.FluidProducer, config => new FluidProducer(config),
                SingleSocket(SocketKind.Fluid, PortDirection.Output, config => _ = new FluidProducer(config)));
            registry.Register(ResourceComponentIds.FluidConsumer, config => new FluidConsumer(config),
                SingleSocket(SocketKind.Fluid, PortDirection.Input, config => _ = new FluidConsumer(config)));
            registry.Register(ResourceComponentIds.FluidPump, config => new FluidPump(config), new ComponentOptions
            {
                Validate = config => _ = new FluidPump(config),
                ConfiguredRequires = config => config.Get("requiresPower", true) ? new[] { ResourceComponentIds.PowerConsumer } : Array.Empty<ContentId>(),
                ResourcePorts = config => new[]
                {
                    new ResourcePortClaim(Socket(config, "input"), SocketKind.Fluid, PortDirection.Input),
                    new ResourcePortClaim(Socket(config, "output"), SocketKind.Fluid, PortDirection.Output)
                }
            });
            registry.Register(ResourceComponentIds.SignalInput, config => new SignalInput(config),
                SingleSocket(SocketKind.Signal, PortDirection.Input, config => _ = new SignalInput(config)));
            registry.Register(ResourceComponentIds.SignalOutput, config => new SignalOutput(config),
                SingleSocket(SocketKind.Signal, PortDirection.Output, config => _ = new SignalOutput(config)));
            registry.Register(ResourceComponentIds.SignalGate, config => new SignalGate(config), new ComponentOptions
            {
                Validate = config => _ = new SignalGate(config),
                Requires = new[] { ResourceComponentIds.SignalInput },
                ConfiguredRequires = config => new[] { SignalGate.TargetOf(config) }
            });
            registry.Register(ResourceComponentIds.ThrustOutput, config => new ThrustOutput(config), new ComponentOptions
            {
                Validate = config => _ = new ThrustOutput(config)
            });
        }

        private static ComponentOptions SingleSocket(SocketKind kind, PortDirection direction,
            Action<ComponentConfiguration> validate) => new()
        {
            Validate = validate,
            ResourcePorts = config => new[] { new ResourcePortClaim(Socket(config), kind, direction) }
        };

        internal static IReadOnlyDictionary<string, PortDirection> Bind(
            PartBuilder part, IReadOnlyList<ComponentSpec> components, ComponentRegistry registry)
        {
            var claims = new Dictionary<string, PortDirection>(StringComparer.Ordinal);
            foreach (var spec in components)
            {
                if (spec.Type == ResourceComponentIds.FluidStorage && part.Sockets.Count(socket => socket.Kind == SocketKind.Fluid) != 1)
                {
                    throw new InvalidDataException($"Part '{part.Id}' needs exactly one fluid socket because the native solver binds tanks by part.");
                }
                var options = registry.Resolve(spec.Type).Options;
                if (options.ResourcePorts == null)
                {
                    continue;
                }
                foreach (var port in options.ResourcePorts(spec.Configuration))
                {
                    if (!part.Sockets.Any(socket => socket.Id == port.Id && socket.Kind == port.Kind))
                    {
                        throw new InvalidDataException($"Part '{part.Id}' component '{spec.Type}' needs a {port.Kind} socket named '{port.Id}'.");
                    }
                    if (!claims.TryAdd(port.Id, port.Direction))
                    {
                        throw new InvalidDataException($"Part '{part.Id}' assigns more than one resource participant to socket '{port.Id}'.");
                    }
                }
            }
            return new ReadOnlyDictionary<string, PortDirection>(claims);
        }

        internal static string Socket(ComponentConfiguration config, string key = "socket") =>
            ContentId.Segment(config.Get<string>(key) ?? throw new InvalidDataException($"'{key}' is required."), key);

        internal static float Rate(ComponentConfiguration config, string key)
            => Number(config, key, MaximumWatts);

        internal static float Number(ComponentConfiguration config, string key, float maximum)
        {
            if (!config.Contains(key))
            {
                throw new InvalidDataException($"'{key}' is required.");
            }
            return InRange(config.Get<float>(key), maximum, key);
        }

        internal static float InRange(float value, float maximum, string key) =>
            float.IsFinite(value) && value >= 0 && value <= maximum ? value :
                throw new ArgumentOutOfRangeException(key, value, $"'{key}' must be finite and within [0, {maximum:R}].");
    }
}
