using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Describes how a part component uses a resource port.</summary>
    public enum PortDirection
    {
        /// <summary>The port has no declared direction.</summary>
        Unspecified,

        /// <summary>The port receives the resource.</summary>
        Input,

        /// <summary>The port supplies the resource.</summary>
        Output,

        /// <summary>The port both receives and supplies the resource.</summary>
        Bidirectional
    }

    /// <summary>Represents a tracked power, fluid or signal socket on a part.</summary>
    public interface IResourcePort
    {
        /// <summary>Gets the part that owns the port.</summary>
        IPart Part { get; }
        /// <summary>Gets the socket ID within its part.</summary>
        string Id { get; }
        /// <summary>Gets the kind of resource carried by the port.</summary>
        SocketKind Kind { get; }
        /// <summary>Gets the native cable slot of the port.</summary>
        byte Slot { get; }
        /// <summary>Gets the direction declared by the part's resource component, if any.</summary>
        PortDirection Direction { get; }
        /// <summary>Gets the local session role of the owning part.</summary>
        SessionRole Role { get; }
        /// <summary>Gets whether the owning part is still tracked.</summary>
        bool IsValid { get; }
        /// <summary>Gets whether the port belongs to a network with a native cable connection.</summary>
        bool IsConnected { get; }
        /// <summary>Gets the current valid network, if one is assigned to this port.</summary>
        IResourceNetwork? Network { get; }
    }

    /// <summary>Represents a resource network tracked within a world session.</summary>
    public interface IResourceNetwork : IGameEntity
    {
        /// <summary>Gets the kind of resource carried by the network.</summary>
        SocketKind Kind { get; }
        /// <summary>Gets the currently tracked ports in this network.</summary>
        IReadOnlyList<IResourcePort> Ports { get; }
    }

    /// <summary>Summarizes the latest allocation of a power network.</summary>
    /// <param name="GenerationCapacityWatts">The generation offered by the network's producers, in watts.</param>
    /// <param name="RequestedWatts">The power requested by loads, in watts, before storage charging.</param>
    /// <param name="DeliveredWatts">The power delivered to loads, in watts, excluding storage charging.</param>
    /// <param name="StorageChargeWatts">The power allocated to charging storage, in watts.</param>
    /// <param name="StorageDischargeWatts">The power supplied by discharging storage, in watts.</param>
    public readonly record struct PowerNetworkReading(float GenerationCapacityWatts, float RequestedWatts,
        float DeliveredWatts, float StorageChargeWatts, float StorageDischargeWatts)
    {
        /// <summary>Gets the part of the load request left unsupplied, in watts.</summary>
        public float UnmetWatts => Math.Max(0, RequestedWatts - DeliveredWatts);
    }

    /// <summary>Represents a tracked native power network.</summary>
    public interface IPowerNetwork : IResourceNetwork
    {
        /// <summary>Gets the latest authoritative allocation reading, when one is available.</summary>
        PowerNetworkReading? Reading { get; }
    }

    /// <summary>Summarizes the fluid and capacity of a network at the last balance.</summary>
    /// <param name="Contents">The fluid identity and quantity currently available.</param>
    /// <param name="Capacity">The network capacity in game fluid units.</param>
    public readonly record struct FluidNetworkReading(FluidContents Contents, float Capacity)
    {
        /// <summary>Gets the free capacity in game fluid units.</summary>
        public float ReceivingCapacity => Math.Max(0, Capacity - Contents.Quantity);
        /// <summary>Gets the ratio of the fluid quantity to capacity, or zero for a network with no capacity.</summary>
        public float FillFraction => Capacity > 0 ? Contents.Quantity / Capacity : 0;
    }

    /// <summary>Represents a tracked native fluid network.</summary>
    public interface IFluidNetwork : IResourceNetwork
    {
        /// <summary>Gets the latest authoritative fluid reading, when one is available.</summary>
        FluidNetworkReading? Reading { get; }
    }

    /// <summary>Represents a tracked native signal network.</summary>
    public interface ISignalNetwork : IResourceNetwork
    {
        /// <summary>Gets the latest finite signal value, or <see langword="null"/> when unavailable.</summary>
        double? Value { get; }
    }

    /// <summary>Provides access to the resource ports on a tracked part.</summary>
    public sealed class PartResources
    {
        internal static PartResources Empty { get; } = new(Array.Empty<ResourcePortView>());
        internal PartResources(ResourcePortView[] ports) => Ports = Array.AsReadOnly(ports);

        /// <summary>Gets the port views associated with the part.</summary>
        public IReadOnlyList<IResourcePort> Ports { get; }
        /// <summary>Finds a valid port by its socket ID.</summary>
        /// <param name="id">The case-sensitive socket ID.</param>
        /// <returns>The matching port, or <see langword="null"/> if it is unavailable.</returns>
        public IResourcePort? GetPort(string id)
        {
            foreach (var port in Ports)
            {
                if (port.Id == id && port.IsValid)
                {
                    return port;
                }
            }
            return null;
        }

        /// <summary>Finds a valid port by resource kind and cable slot.</summary>
        /// <param name="kind">The resource socket kind.</param>
        /// <param name="slot">The native cable slot.</param>
        /// <returns>The matching port, or <see langword="null"/> if it is unavailable.</returns>
        public IResourcePort? GetPort(SocketKind kind, byte slot)
        {
            foreach (var port in Ports)
            {
                if (port.Kind == kind && port.Slot == slot && port.IsValid)
                {
                    return port;
                }
            }
            return null;
        }
    }

    /// <summary>Provides game-thread access to the tracked resource networks in a world.</summary>
    public sealed class WorldResources
    {
        private readonly WorldView _world;
        private readonly EntityIndex<IResourceNetwork> _networks = new();
        internal WorldResources(WorldView world) => _world = world;

        /// <summary>Gets a read-only snapshot of the current resource networks.</summary>
        public IReadOnlyList<IResourceNetwork> Networks
        {
            get
            {
                _world.CheckThread();
                return _networks.Snapshot;
            }
        }
        /// <summary>Resolves a session-scoped network handle.</summary>
        /// <param name="handle">The handle of the network to look up.</param>
        /// <returns>The tracked network, or <see langword="null"/> if no network matches.</returns>
        public IResourceNetwork? FindNetwork(EntityHandle handle)
        {
            _world.CheckThread();
            return _networks.Find(handle);
        }

        internal T Add<T>(T network) where T : ResourceNetworkView
        {
            _networks.Add(network);
            return network;
        }

        internal void Remove(ResourceNetworkView network)
        {
            _networks.Remove(network);
            network.Invalidate();
        }

        internal void Clear()
        {
            foreach (var network in _networks.Snapshot)
            {
                Remove((ResourceNetworkView)network);
            }
        }
    }

    internal abstract class ResourceNetworkView : EntityView, IResourceNetwork
    {
        private IReadOnlyList<IResourcePort> _ports = Array.Empty<IResourcePort>();
        internal bool HasPeers { get; private set; }
        public SocketKind Kind { get; }
        public IReadOnlyList<IResourcePort> Ports
        {
            get
            {
                CheckLive();
                return _ports;
            }
        }

        protected ResourceNetworkView(WorldView world, SocketKind kind) : base(world, world.Next(), null) => Kind = kind;

        internal void SetPorts(IResourcePort[] ports, bool hasPeers)
        {
            _ports = Array.AsReadOnly(ports);
            HasPeers = hasPeers;
        }

        protected override void Release()
        {
            _ports = Array.Empty<IResourcePort>();
            HasPeers = false;
        }
    }

    internal sealed class PowerNetworkView : ResourceNetworkView, IPowerNetwork
    {
        internal PowerNetworkView(WorldView world) : base(world, SocketKind.Power) { }
        private PowerNetworkReading? _reading;
        public PowerNetworkReading? Reading
        {
            get
            {
                CheckLive();
                return _reading;
            }
        }
        internal void Record(PowerNetworkReading reading) => _reading = reading;
    }

    internal sealed class FluidNetworkView : ResourceNetworkView, IFluidNetwork
    {
        internal FluidNetworkView(WorldView world) : base(world, SocketKind.Fluid) { }
        private FluidNetworkReading? _reading;
        public FluidNetworkReading? Reading
        {
            get
            {
                CheckLive();
                return _reading;
            }
        }
        internal void Record(FluidNetworkReading reading) => _reading = reading;
    }

    internal sealed class SignalNetworkView : ResourceNetworkView, ISignalNetwork
    {
        internal SignalNetworkView(WorldView world) : base(world, SocketKind.Signal) { }
        private double? _value;
        public double? Value
        {
            get
            {
                CheckLive();
                return _value;
            }
        }
        internal void Record(double value) => _value = double.IsFinite(value) ? value : null;
    }

    internal sealed class ResourcePortView : IResourcePort
    {
        private ResourceNetworkView? _network;
        internal ResourcePortView(IPart part, string id, SocketKind kind, byte slot, PortDirection direction) =>
            (Part, Id, Kind, Slot, Direction) = (part, id, kind, slot, direction);

        public IPart Part { get; }
        public string Id { get; }
        public SocketKind Kind { get; }
        public byte Slot { get; }
        public PortDirection Direction { get; }
        public SessionRole Role => Part.Role;
        public bool IsValid => Part.IsValid;
        public bool IsConnected => Network is ResourceNetworkView { HasPeers: true };
        public IResourceNetwork? Network => IsValid && _network is { IsValid: true } ? _network : null;
        internal void Join(ResourceNetworkView? network) => _network = network;
    }
}
