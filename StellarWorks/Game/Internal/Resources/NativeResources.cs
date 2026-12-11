using System.Globalization;
using global::Core.Services;
using Ships;
using Ships.Cables;
using Ships.Cables.Fluids;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Settings;
using StellarWorks.Gameplay;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal.Resources
{
    internal sealed class NativeResources : IDisposable
    {
        private readonly WorldView _world;
        private readonly GameplayServices _gameplay;
        private readonly NativePartFactory _factory;
        private readonly Dictionary<IPart, PortBinding> _parts = new();
        private readonly Dictionary<PartSettings, SocketLayout[]> _layouts = new();
        private readonly Dictionary<ResourcePortView, Connection> _connectionsBefore = new();
        private readonly Dictionary<IResourcePort, SupplyChange> _supplyChanges = new();
        private readonly Dictionary<IResourcePort, SignalChange> _signalChanges = new();
        private readonly Dictionary<IResourcePort, FluidChange> _fluidChanges = new();
        private readonly Dictionary<SocketKind, NativeNetworkTracker> _topologies = new();
        private ConnectionsTracker? _connections;
        private bool _disposed;

        internal NativeResources(WorldView world, GameplayServices gameplay, NativePartFactory factory)
        {
            (_world, _gameplay, _factory) = (world, gameplay, factory);
            var power = AddTopology(SocketKind.Power, () => new PowerNetworkView(world));
            var fluid = AddTopology(SocketKind.Fluid, () => new FluidNetworkView(world));
            var signal = AddTopology(SocketKind.Signal, () => new SignalNetworkView(world));
            if (world.Role == SessionRole.Authority)
            {
                Power = new NativePowerAdapter(world, power, SupplyChanged);
                Fluid = new NativeFluidAdapter(world, fluid, FluidChanged, factory.Content);
                Signal = new NativeSignalAdapter(world, signal, SignalChanged);
            }
        }

        internal NativePowerAdapter? Power { get; }
        internal NativeFluidAdapter? Fluid { get; }
        internal NativeSignalAdapter? Signal { get; }
        internal long StepNumber { get; private set; }
        private FluidsServerTracker? _fluidStepTracker;
        private float _stepSeconds;

        internal void BeginFluidStep(FluidsServerTracker tracker)
        {
            _fluidStepTracker = tracker;
            _stepSeconds = 0;
        }

        internal void BeforePower(NativeWorld world, float seconds)
        {
            StepNumber++;
            _stepSeconds = seconds;
            if (_fluidStepTracker != null && _gameplay.BeforePower.Any)
            {
                PublishStep(world, _fluidStepTracker, seconds, settling: false);
            }
        }

        internal void BeforeFluidBalance(NativeWorld world, FluidsServerTracker tracker, float seconds)
        {
            var matching = ReferenceEquals(_fluidStepTracker, tracker) && _stepSeconds == seconds;
            _fluidStepTracker = null;
            if (matching && _gameplay.BeforeFluidBalance.Any && Fluid is { } fluid)
            {
                fluid.SettlingTracker = tracker;
                try
                {
                    PublishStep(world, tracker, seconds, settling: true);
                }
                finally
                {
                    fluid.SettlingTracker = null;
                }
            }
        }

        private void PublishStep(NativeWorld world, FluidsServerTracker tracker, float seconds, bool settling)
        {
            if (!_world.CanMutate || !float.IsFinite(seconds) || seconds <= 0)
            {
                return;
            }
            var step = new ResourceStep(world, _factory.Content, tracker, StepNumber, seconds, settling);
            try
            {
                (settling ? _gameplay.BeforeFluidBalance : _gameplay.BeforePower).Publish(step);
            }
            finally
            {
                step.Close();
            }
        }

        internal FluidGroupServerState? FluidGroup(FluidsServerTracker tracker, IResourcePort? port)
        {
            if (port is not { IsConnected: true, Kind: SocketKind.Fluid, Role: SessionRole.Authority } ||
                !_parts.TryGetValue(port.Part, out var binding) || !binding.Registered || !binding.Ports.Contains(port))
            {
                return null;
            }
            return tracker.TryGetGroupFromSocket(binding.Address(port), out var group) ? group : null;
        }

        private NativeNetworkTracker AddTopology(SocketKind kind, Func<ResourceNetworkView> create)
        {
            var tracker = new NativeNetworkTracker(_world, create, Changing);
            _topologies.Add(kind, tracker);
            return tracker;
        }

        internal void Track(PartView part, StatefulPart native, uint ship)
        {
            if (_topologies.Count == 0)
            {
                return;
            }
            if (_parts.TryGetValue(part, out var existing))
            {
                if (existing.Registered && existing.Ship == ship && existing.Part == native.Id)
                {
                    return;
                }
                RemovePorts(existing);
                existing.Ship = ship;
                existing.Part = native.Id;
                AddPorts(existing);
                return;
            }

            if (!_layouts.TryGetValue(native.Settings, out var sockets))
            {
                _layouts.Add(native.Settings, sockets = ReadLayout(native.Settings));
            }
            if (sockets.Length == 0)
            {
                return;
            }
            var ports = Array.ConvertAll(sockets, socket => new ResourcePortView(part, socket.Id, socket.Kind, socket.Slot, socket.Direction));
            var binding = new PortBinding(ship, native.Id, ports);
            _parts.Add(part, binding);
            part.Resources = new PartResources(ports);
            AddPorts(binding);
        }

        internal void Untrack(IPart part)
        {
            if (_parts.Remove(part, out var binding))
            {
                RemovePorts(binding);
            }
        }

        internal void Suspend(IPart part)
        {
            if (_parts.TryGetValue(part, out var binding))
            {
                RemovePorts(binding);
            }
        }

        internal void RefreshTopology()
        {
            if (_disposed || _topologies.Count == 0)
            {
                return;
            }
            if (_connections == null)
            {
                _connections = _world.Role == SessionRole.Authority
                ? ServiceLocator.GetService<ConnectionsServerTracker>()
                : ServiceLocator.GetService<ConnectionsClientTracker>();
            }
            if (_connections == null)
            {
                return;
            }
            foreach (var (kind, tracker) in _topologies)
            {
                var map = kind switch
                {
                    SocketKind.Power => ResourcePatches.PowerGroups(_connections),
                    SocketKind.Fluid => FluidPatches.FluidGroups(_connections),
                    SocketKind.Signal => SignalPatches.SignalGroups(_connections),
                    _ => throw new InvalidOperationException($"No native group map for '{kind}'.")
                };
                if (map != null)
                {
                    tracker.Attach(map);
                }
                tracker.Refresh();
            }
        }

        internal void Flush()
        {
            if (_world.State != WorldState.Loaded)
            {
                return;
            }
            RefreshTopology();
            foreach (var (port, previous) in _connectionsBefore)
            {
                var current = Connection.Read(port);
                if (previous != current && _gameplay.ResourceConnection.Any)
                {
                    _gameplay.ResourceConnection.Publish(new ResourceConnectionChangedEvent(_world, port,
                    previous.Network, current.Network, previous.Connected, current.Connected));
                }
            }
            _connectionsBefore.Clear();
            foreach (var (port, change) in _supplyChanges)
            {
                var consumer = change.Consumer;
                if (port.IsValid && _gameplay.PowerSupply.Any && (change.Before != consumer.Supply || change.WasOperating != consumer.IsOperational))
                {
                    _gameplay.PowerSupply.Publish(new PowerSupplyChangedEvent(_world, port, change.Before,
                    consumer.Supply, consumer.IsOperational, consumer.DeliveredWatts));
                }
            }
            _supplyChanges.Clear();
            foreach (var (port, change) in _signalChanges)
            {
                if (port.IsValid && _gameplay.SignalValue.Any && change.Before != change.Input.Reading)
                {
                    _gameplay.SignalValue.Publish(new SignalValueChangedEvent(_world, port, change.Before, change.Input.Reading));
                }
            }
            _signalChanges.Clear();
            foreach (var (port, change) in _fluidChanges)
            {
                var rate = change.Component.ActualRatePerSecond;
                if (port.IsValid && _gameplay.FluidTransfer.Any && change.WasTransferring != (rate > 0))
                {
                    _gameplay.FluidTransfer.Publish(new FluidTransferChangedEvent(_world, port, change.Outlet, change.WasTransferring, rate));
                }
            }
            _fluidChanges.Clear();
        }

        private SocketLayout[] ReadLayout(PartSettings settings)
        {
            if (_factory.TryGet(settings, out var native))
            {
                return native.Definition.Sockets.Where(socket => _topologies.ContainsKey(socket.Kind))
                .Select(socket => new SocketLayout(socket.Id, socket.Kind, socket.Slot!.Value,
                    native.Definition.ResourcePorts.TryGetValue(socket.Id, out var direction) ? direction : PortDirection.Unspecified)).ToArray();
            }
            if (settings.part == null)
            {
                return Array.Empty<SocketLayout>();
            }
            return settings.part.GetComponentsInChildren<SocketObject>().Select(socket => new SocketLayout(
                    "slot_" + socket.Id.ToString(CultureInfo.InvariantCulture), Kind(socket.Type), socket.Id, PortDirection.Unspecified))
                .Where(socket => _topologies.ContainsKey(socket.Kind)).Distinct().ToArray();
        }

        private static SocketKind Kind(CableType type) => type switch
        {
            CableType.Power => SocketKind.Power,
            CableType.Fluid => SocketKind.Fluid,
            CableType.Signal => SocketKind.Signal,
            _ => SocketKind.Structural
        };

        private void AddPorts(PortBinding binding)
        {
            foreach (var port in binding.Ports)
            {
                _topologies[port.Kind].Add(binding.Address(port), port);
            }
            binding.Registered = true;
        }

        private void RemovePorts(PortBinding binding)
        {
            if (!binding.Registered)
            {
                return;
            }
            foreach (var port in binding.Ports)
            {
                _topologies[port.Kind].Remove(binding.Address(port), port);
            }
            binding.Registered = false;
        }

        private void Changing(ResourcePortView port)
        {
            if (!_disposed && _gameplay.ResourceConnection.Any)
            {
                _connectionsBefore.TryAdd(port, Connection.Read(port));
            }
        }

        private void SupplyChanged(IResourcePort port, PowerConsumer consumer, PowerSupply before, bool wasOperating)
        {
            if (_gameplay.PowerSupply.Any)
            {
                _supplyChanges.TryAdd(port, new SupplyChange(consumer, before, wasOperating));
            }
        }

        private void SignalChanged(IResourcePort port, SignalInput input, SignalReading before)
        {
            if (_gameplay.SignalValue.Any)
            {
                _signalChanges.TryAdd(port, new SignalChange(input, before));
            }
        }

        private void FluidChanged(IResourcePort port, IResourcePort? outlet, FluidTransferComponent component, bool before)
        {
            if (_gameplay.FluidTransfer.Any)
            {
                _fluidChanges.TryAdd(port, new FluidChange(outlet, component, before));
            }
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var topology in _topologies.Values)
            {
                topology.Dispose();
            }
            Power?.Clear();
            Fluid?.Clear();
            Signal?.Clear();
            _parts.Clear();
            _layouts.Clear();
            _connectionsBefore.Clear();
            _supplyChanges.Clear();
            _signalChanges.Clear();
            _fluidChanges.Clear();
            _connections = null;
            _fluidStepTracker = null;
        }

        internal static bool IsSimulated(PartInstance part, TrackedShipServer ship, StatefulPart native) =>
            part.Active && ship.IsRigidbodyLoaded &&
            ship.TryGetStatefulPart(native.Id, out var active) && ReferenceEquals(active, native);

        private sealed class PortBinding
        {
            internal PortBinding(uint ship, ushort part, ResourcePortView[] ports) => (Ship, Part, Ports) = (ship, part, ports);
            internal uint Ship;
            internal ushort Part;
            internal bool Registered;
            internal ResourcePortView[] Ports { get; }
            internal EntityPartSocket Address(IResourcePort port) => new(Ship, Part, port.Slot);
        }

        private readonly record struct SocketLayout(string Id, SocketKind Kind, byte Slot, PortDirection Direction);
        private readonly record struct Connection(EntityHandle? Network, bool Connected)
        {
            internal static Connection Read(IResourcePort port) => new(port.Network?.Handle, port.IsConnected);
        }
        private readonly record struct SupplyChange(PowerConsumer Consumer, PowerSupply Before, bool WasOperating);
        private readonly record struct SignalChange(SignalInput Input, SignalReading Before);
        private readonly record struct FluidChange(IResourcePort? Outlet, FluidTransferComponent Component, bool WasTransferring);
    }
}
