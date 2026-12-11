using System.Runtime.CompilerServices;
using Ships;
using Ships.Cables.Fluids;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Model.Parts.StateTypes;
using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal.Resources
{
    internal sealed class NativeFluidAdapter
    {
        private static readonly ConditionalWeakTable<StatefulPart, Tank> NativeTanks = new();
        private readonly WorldView _world;
        private readonly NativeNetworkTracker _topology;
        private readonly NativeContent _content;
        private readonly Action<IResourcePort, IResourcePort?, FluidTransferComponent, bool> _changed;
        private readonly Dictionary<PartInstance, Entry> _parts = new();
        private Entry[]? _ordered;

        internal FluidsServerTracker? SettlingTracker { private get; set; }

        internal NativeFluidAdapter(WorldView world, NativeNetworkTracker topology,
            Action<IResourcePort, IResourcePort?, FluidTransferComponent, bool> changed, NativeContent content) =>
            (_world, _topology, _changed, _content) = (world, topology, changed, content);

        internal void Register(PartInstance instance, TrackedShipServer ship, StatefulPart native)
        {
            var storage = instance.Get<FluidStorage>();
            var producer = instance.Get<FluidProducer>();
            var consumer = instance.Get<FluidConsumer>();
            var pump = instance.Get<FluidPump>();
            if (storage == null && producer == null && consumer == null && pump == null)
            {
                return;
            }

            var entry = new Entry(instance, ship, native);
            if (storage != null)
            {
                var port = RequirePort(storage);
                entry.Storage = new Tank(_world, instance, storage, _content);
                NativeTanks.Remove(native);
                NativeTanks.Add(native, entry.Storage);
                storage.Fill = (fluid, quantity) => FillTank(entry, storage, port, fluid, quantity);
            }
            if (producer != null)
            {
                entry.Production = new Transfer(producer, RequirePort(producer), _content.FluidNumber(producer.FluidId));
            }
            if (consumer != null)
            {
                entry.Consumption = new Transfer(consumer, RequirePort(consumer), _content.FluidNumber(consumer.FluidId));
            }
            if (pump != null)
            {
                entry.Pump = new Transfer(pump, RequirePort(pump));
                entry.PumpOutput = pump.Output ?? throw new InvalidDataException($"Missing fluid pump outlet '{pump.OutputSocketId}'.");
                entry.PumpPower = instance.Get<PowerConsumer>();
            }
            _parts.Add(instance, entry);
            _ordered = null;
        }

        private static IResourcePort RequirePort(ResourcePortComponent component) => component.Port ??
            throw new InvalidDataException($"Missing fluid port '{component.SocketId}' on '{component.Part.Definition.Id}'.");

        private float FillTank(Entry entry, FluidStorage storage, IResourcePort port, ContentId fluid, float quantity)
        {
            var before = storage.Contents;
            if (!_world.CanMutate || !port.IsValid || !entry.IsSimulated || before.Quantity >= storage.Capacity ||
                (before.FluidId is { } existing && existing != fluid) ||
                _content.TryItem(fluid) is not { isFluid: true, id: > 0 } item)
            {
                return 0;
            }

            FluidGroupServerState? group = null;
            var socket = new EntityPartSocket(entry.Ship.Id, entry.Native.Id, port.Slot);
            if (_topology.HasGroup(socket))
            {
                if (SettlingTracker is not { } tracker || !tracker.TryGetGroupFromSocket(socket, out group) ||
                    !CanReceive(group, item.id))
                {
                    return 0;
                }
                quantity = Math.Min(quantity, group.ReceivingCapacity);
            }

            var target = Math.Min(storage.Capacity, (double)before.Quantity + quantity);
            var next = (float)target;
            if (next > target)
            {
                next = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(next) - 1);
            }
            var added = next - before.Quantity;
            if (!(added > 0))
            {
                return 0;
            }

            if (group != null)
            {
                group.InitialTotalFluid += added;
                group.FluidItemId = item.id;
            }
            storage.Record(_content.FluidReading(item.id, next), storage.NetRate);
            return added;
        }

        internal void Move(PartInstance instance, TrackedShipServer ship)
        {
            if (_parts.TryGetValue(instance, out var entry))
            {
                entry.Ship = ship;
            }
        }

        internal void Remove(PartInstance instance)
        {
            if (!_parts.Remove(instance, out var entry))
            {
                return;
            }
            entry.Storage?.Release();
            _ordered = null;
        }

        internal void Request(FluidsServerTracker tracker, float seconds)
        {
            if (!CanRun(seconds))
            {
                return;
            }
            foreach (var entry in Ordered())
            {
                var active = entry.IsSimulated;
                if (entry.Production is { Component: FluidProducer producer } production)
                {
                    production.Amount = 0;
                    if (active && producer.IsEnabledForSimulation && entry.Group(tracker, production.Port) is { } group && CanReceive(group, production.Item))
                    {
                        production.Amount = producer.RatePerSecond * seconds;
                        group.AddProductionTarget(production.Amount);
                    }
                }
                if (entry.Consumption is { Component: FluidConsumer consumer } consumption)
                {
                    consumption.Amount = 0;
                    if (active && consumer.IsEnabledForSimulation && entry.Group(tracker, consumption.Port) is { } group && group.FluidItemId == consumption.Item)
                    {
                        consumption.Amount = consumer.RatePerSecond * seconds;
                        group.AddConsumptionTarget(consumption.Amount);
                    }
                }
            }
        }

        internal bool StageTransfers(FluidsServerTracker tracker, float seconds)
        {
            if (!CanRun(seconds))
            {
                return false;
            }

            foreach (var entry in Ordered())
            {
                if (entry.Storage != null)
                {
                    entry.Storage.Committed = false;
                }
                var isSimulated = entry.IsSimulated;
                StageProduction(tracker, seconds, entry, isSimulated);
                StageConsumption(tracker, seconds, entry, isSimulated);
                StagePumpTransfer(tracker, seconds, entry, isSimulated);
            }
            return true;
        }

        private void StageProduction(FluidsServerTracker tracker, float seconds, Entry entry, bool isSimulated)
        {
            if (entry.Production is { Component: FluidProducer producer } production)
            {
                var actual = 0f;
                if (isSimulated && producer.IsEnabledForSimulation && production.Amount > 0 &&
                    entry.Group(tracker, production.Port) is { } group && CanReceive(group, production.Item))
                {
                    actual = Math.Min(group.ReceivingCapacity, production.Amount * group.EffectiveNormalizedProductionRate);
                    if (actual > 0)
                    {
                        group.AddFluid(production.Item, actual);
                    }
                }
                RecordTransfer(production, null, actual / seconds);
            }
        }

        private void StageConsumption(FluidsServerTracker tracker, float seconds, Entry entry, bool isSimulated)
        {
            if (entry.Consumption is { Component: FluidConsumer consumer } consumption)
            {
                var actual = 0f;
                if (isSimulated && consumer.IsEnabledForSimulation && consumption.Amount > 0 &&
                    entry.Group(tracker, consumption.Port) is { } group && group.FluidItemId == consumption.Item)
                {
                    actual = Math.Min(group.Available, consumption.Amount * group.EffectiveNormalizedConsumptionRate);
                    if (actual > 0)
                    {
                        group.RemoveFluid(actual);
                    }
                }
                RecordTransfer(consumption, null, actual / seconds);
            }
        }

        private void StagePumpTransfer(FluidsServerTracker tracker, float seconds, Entry entry, bool isSimulated)
        {
            if (entry.Pump is { Component: FluidPump pump } transfer)
            {
                var actual = 0f;
                if (isSimulated && pump.IsEnabledForSimulation && (!pump.RequiresPower || entry.PumpPower?.IsOperational == true) &&
                    entry.Group(tracker, transfer.Port) is { FluidItemId: > 0 } input &&
                    entry.Group(tracker, entry.PumpOutput!) is { } output &&
                    !ReferenceEquals(input, output) && CanReceive(output, input.FluidItemId))
                {
                    actual = Math.Min(pump.RatePerSecond * seconds, Math.Min(input.Available, output.ReceivingCapacity));
                    if (actual > 0)
                    {
                        input.RemoveFluid(actual);
                        output.AddFluid(input.FluidItemId, actual);
                    }
                }
                RecordTransfer(transfer, entry.PumpOutput, actual / seconds);
            }
        }

        private void RecordTransfer(Transfer transfer, IResourcePort? outlet, float rate)
        {
            var wasTransferring = transfer.Component.ActualRatePerSecond > 0;
            transfer.Component.Record(rate);
            if (wasTransferring != (rate > 0))
            {
                _changed(transfer.Port, outlet, transfer.Component, wasTransferring);
            }
        }

        internal void Finish(Dictionary<uint, FluidGroupServerState> groups)
        {
            foreach (var entry in Ordered())
            {
                entry.Storage?.EndStep();
            }
            foreach (var (id, group) in groups)
            {
                if (_topology.Find(id) is FluidNetworkView view)
                {
                    view.Record(new FluidNetworkReading(_content.FluidReading(group.FluidItemId, group.Available),
                    group.FluidCapacity));
                }
            }
        }

        private bool CanRun(float seconds) => _world.CanMutate && float.IsFinite(seconds) && seconds > 0;
        private static bool CanReceive(FluidGroupServerState group, uint item) => group.FluidItemId == 0 || group.FluidItemId == item;
        private Entry[] Ordered() => _ordered ??= _parts.Values.OrderBy(entry => entry.Instance.Id).ToArray();

        internal void Clear()
        {
            foreach (var entry in _parts.Values)
            {
                entry.Storage?.Release();
            }
            _parts.Clear();
            _ordered = null;
        }

        internal static IStatefulPartState Resolve(StatefulPart part) =>
            part.Settings.id >= 10001 && NativeTanks.TryGetValue(part, out var tank) ? tank : part.State;

        private sealed class Entry
        {
            internal Entry(PartInstance instance, TrackedShipServer ship, StatefulPart native) => (Instance, Ship, Native) = (instance, ship, native);
            internal PartInstance Instance { get; }
            internal TrackedShipServer Ship;
            internal StatefulPart Native { get; }
            internal Tank? Storage;
            internal Transfer? Production;
            internal Transfer? Consumption;
            internal Transfer? Pump;
            internal IResourcePort? PumpOutput;
            internal PowerConsumer? PumpPower;
            internal bool IsSimulated => NativeResources.IsSimulated(Instance, Ship, Native);
            internal FluidGroupServerState? Group(FluidsServerTracker tracker, IResourcePort port) =>
                port.IsConnected && tracker.TryGetGroupFromSocket(new EntityPartSocket(Ship.Id, Native.Id, port.Slot), out var group) ? group : null;
        }

        private sealed record Transfer(FluidTransferComponent Component, IResourcePort Port, uint Item = 0)
        {
            internal float Amount;
        }

        internal sealed class Tank : IStatefulPartWithFluidContainer
        {
            private readonly WorldView _world;
            private readonly PartInstance _part;
            private readonly NativeContent _content;
            private FluidStorage? _storage;
            private uint _pendingItem;
            private float _pendingQuantity;
            private float _pendingRate;

            internal Tank(WorldView world, PartInstance part, FluidStorage storage, NativeContent content)
            {
                (_world, _part, _storage, _content) = (world, part, storage, content);
                if (storage.Contents.FluidId is { } saved)
                {
                    storage.Record(content.FluidReading(content.FluidNumber(saved), storage.Contents.Quantity), 0);
                }
            }
            public float FluidCapacity => _storage?.Capacity ?? 0;
            public uint FluidItemId => _storage?.Contents.ItemNumber ?? 0;
            public float FluidQuantity => _storage?.Contents.Quantity ?? 0;
            public float FluidFlow => _storage?.NetRate ?? 0;
            internal bool Committed;

            public IStatefulPartWithFluidContainer WithFluid(uint item, float quantity, float flow)
            {
                (_pendingItem, _pendingQuantity, _pendingRate) = (item, quantity, flow);
                return this;
            }

            internal void Commit()
            {
                if (_storage == null || !_part.Active || !_world.CanMutate)
                {
                    return;
                }
                _storage.Record(_content.FluidReading(_pendingItem, _pendingQuantity), _pendingRate);
                Committed = true;
            }

            internal void EndStep()
            {
                if (!Committed && _storage is { NetRate: not 0 } storage)
                {
                    storage.Record(storage.Contents, 0);
                }
            }

            internal void Release()
            {
                if (_storage is { } storage)
                {
                    storage.Fill = null;
                    _storage = null;
                }
            }
        }
    }
}
