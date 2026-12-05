using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public enum PortDirection { Unspecified, Input, Output, Bidirectional }

    public interface IResourcePort
    {
        IPart Part { get; }
        string Id { get; }
        SocketKind Kind { get; }
        byte Slot { get; }
        PortDirection Direction { get; }
        SessionRole Role { get; }
        bool IsValid { get; }
        bool IsConnected { get; }
        IResourceNetwork? Network { get; }
    }

    public interface IResourceNetwork : IGameEntity
    {
        SocketKind Kind { get; }
        IReadOnlyList<IResourcePort> Ports { get; }
    }

    public readonly record struct PowerNetworkReading(float GenerationCapacityWatts, float RequestedWatts,
        float DeliveredWatts, float StorageChargeWatts, float StorageDischargeWatts)
    {
        public float UnmetWatts => Math.Max(0, RequestedWatts - DeliveredWatts);
    }

    public interface IPowerNetwork : IResourceNetwork
    {
        PowerNetworkReading? Reading { get; }
    }

    public readonly record struct FluidNetworkReading(FluidContents Contents, float Capacity)
    {
        public float ReceivingCapacity => Math.Max(0, Capacity - Contents.Quantity);
        public float FillFraction => Capacity > 0 ? Contents.Quantity / Capacity : 0;
    }

    public interface IFluidNetwork : IResourceNetwork
    {
        FluidNetworkReading? Reading { get; }
    }

    public interface ISignalNetwork : IResourceNetwork
    {
        double? Value { get; }
    }

    public sealed class PartResources
    {
        internal static PartResources Empty { get; } = new(Array.Empty<ResourcePortView>());
        internal PartResources(ResourcePortView[] ports) => Ports = Array.AsReadOnly(ports);

        public IReadOnlyList<IResourcePort> Ports { get; }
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

    public sealed class WorldResources
    {
        private readonly WorldView _world;
        private readonly EntityIndex<IResourceNetwork> _networks = new();
        internal WorldResources(WorldView world) => _world = world;

        public IReadOnlyList<IResourceNetwork> Networks
        {
            get
            {
                _world.CheckThread();
                return _networks.Snapshot;
            }
        }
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
