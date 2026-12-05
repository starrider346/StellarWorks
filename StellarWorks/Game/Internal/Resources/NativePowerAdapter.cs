using Ships;
using Ships.Cables.Power;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using StellarWorks.Gameplay;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal.Resources
{
    internal sealed class NativePowerAdapter
    {
        private readonly WorldView _world;
        private readonly NativeNetworkTracker _topology;
        private readonly Action<IResourcePort, PowerConsumer, PowerSupply, bool> _supplyChanged;
        private readonly Dictionary<PartInstance, Participant[]> _parts = new();
        private readonly Dictionary<PowerGroupServerState, int> _groupIndex = new();
        private readonly List<GroupStep> _groupSteps = new();
        private Participant[]? _ordered;

        internal NativePowerAdapter(WorldView world, NativeNetworkTracker topology,
            Action<IResourcePort, PowerConsumer, PowerSupply, bool> supplyChanged) =>
            (_world, _topology, _supplyChanged) = (world, topology, supplyChanged);

        internal void Register(PartInstance instance, TrackedShipServer ship, StatefulPart native)
        {
            var producer = instance.Get<PowerProducer>();
            var consumer = instance.Get<PowerConsumer>();
            var storage = instance.Get<PowerStorage>();
            if (producer == null && consumer == null && storage == null)
            {
                return;
            }
            var participants = new List<Participant>(3);
            Include(producer);
            Include(consumer);
            Include(storage);
            _parts.Add(instance, participants.ToArray());
            _ordered = null;

            void Include(ResourceComponent? component)
            {
                if (component == null)
                {
                    return;
                }
                var port = component.Port ?? throw new InvalidDataException($"Missing power port '{component.SocketId}' on {instance.Definition.Id}.");
                participants.Add(new Participant(instance, ship, native, component, port));
            }
        }

        internal void Move(PartInstance instance, TrackedShipServer ship)
        {
            if (!_parts.TryGetValue(instance, out var entries))
            {
                return;
            }
            foreach (var entry in entries)
            {
                entry.Ship = ship;
            }
        }

        internal void Remove(PartInstance instance)
        {
            if (_parts.Remove(instance))
            {
                _ordered = null;
            }
        }

        internal bool Prepare(PowerServerTracker tracker, float seconds)
        {
            if (!_world.CanMutate || !float.IsFinite(seconds) || seconds <= 0)
            {
                return false;
            }
            _groupIndex.Clear();
            _groupSteps.Clear();
            _ordered ??= _parts.OrderBy(pair => pair.Key.Id).SelectMany(pair => pair.Value).ToArray();

            foreach (var entry in _ordered)
            {
                entry.Group = null;
                entry.StepEnergy = 0;
                if (!entry.Active || !tracker.TryGetGroupFromSocket(entry.Address, out var native))
                {
                    continue;
                }
                entry.Group = native;
                if (!entry.Component.IsEnabledForSimulation)
                {
                    continue;
                }
                switch (entry.Component)
                {
                    case PowerProducer producer when producer.OutputLimitWatts > 0:
                        entry.StepEnergy = producer.OutputLimitWatts * (double)seconds;
                        AddOrdinary(native, entry.StepEnergy, producer: true);
                        break;
                    case PowerConsumer consumer when consumer.RequestedWatts > 0:
                        entry.StepEnergy = consumer.RequestedWatts * (double)seconds;
                        AddOrdinary(native, entry.StepEnergy, producer: false);
                        break;
                }
            }

            foreach (var entry in _ordered)
            {
                if (entry.Group == null || entry.Component is not PowerStorage { IsEnabledForSimulation: true } storage)
                {
                    continue;
                }
                var index = GroupIndex(entry.Group);
                var step = _groupSteps[index];
                var surplus = step.Generation - step.Demand;
                if (surplus == 0)
                {
                    continue;
                }
                entry.StepEnergy = storage.Limit(surplus > 0, seconds);
                step.StorageLimit += entry.StepEnergy;
                _groupSteps[index] = step;
            }

            CalculateStorageOffers();

            ApplyPreparedOffers();
            return true;
        }

        private void CalculateStorageOffers()
        {
            for (var index = 0; index < _groupSteps.Count; index++)
            {
                var step = _groupSteps[index];
                var surplus = (double)step.Generation - step.Demand;
                var magnitude = Math.Min(Math.Abs(surplus), step.StorageLimit);
                var demand = step.Demand;
                var production = step.Generation;
                if (surplus > 0)
                {
                    demand = IncreaseTotal(demand, magnitude);
                }
                else
                {
                    production = IncreaseTotal(production, magnitude);
                }
                step.OfferedStorage = surplus > 0 ? demand - (double)step.Demand : step.Generation - (double)production;
                _groupSteps[index] = step;
            }
        }

        private static float IncreaseTotal(float baseline, double requested)
        {
            var exact = baseline + requested;
            var result = (float)exact;
            return result <= exact ? result : BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(result) - 1);
        }

        private void ApplyPreparedOffers()
        {
            foreach (var step in _groupSteps)
            {
                step.Native.TotalPowerNeeded = (float)(step.Demand + Math.Max(0, step.OfferedStorage));
                step.Native.TotalPowerProductionCapacity = (float)(step.Generation + Math.Max(0, -step.OfferedStorage));
            }
        }

        internal void Finish(Dictionary<uint, PowerGroupServerState> groups, float seconds)
        {
            foreach (var entry in _ordered!)
            {
                var group = entry.Group;
                var generator = group?.NormalizedGeneratorRate ?? 0;
                var consumer = group?.NormalizedConsumerRate ?? 0;
                switch (entry.Component)
                {
                    case PowerProducer producer:
                        producer.Record((float)(entry.StepEnergy * generator / seconds));
                        break;
                    case PowerConsumer load:
                        var before = load.Supply;
                        var wasOperating = load.IsOperational;
                        load.Record((float)(entry.StepEnergy / seconds), (float)(entry.StepEnergy * consumer / seconds),
                            consumer, group != null && entry.Port.IsConnected);
                        if (load.Supply != before || load.IsOperational != wasOperating)
                        {
                            _supplyChanged(entry.Port, load, before, wasOperating);
                        }
                        break;
                    case PowerStorage battery:
                        var allocation = 0d;
                        if (group != null && entry.StepEnergy > 0)
                        {
                            var step = _groupSteps[_groupIndex[group]];
                            var rate = step.OfferedStorage >= 0 ? consumer : generator;
                            allocation = step.OfferedStorage * (entry.StepEnergy / step.StorageLimit) * rate;
                        }
                        battery.Record(allocation, seconds);
                        break;
                }
            }

            foreach (var (id, native) in groups)
            {
                if (_topology.Find(id) is not PowerNetworkView network)
                {
                    continue;
                }
                var step = _groupIndex.TryGetValue(native, out var index) ? _groupSteps[index] : new GroupStep(native);
                var charge = Math.Max(0, step.OfferedStorage) * native.NormalizedConsumerRate;
                var discharge = Math.Max(0, -step.OfferedStorage) * native.NormalizedGeneratorRate;
                network.Record(new PowerNetworkReading(step.Generation / seconds, step.Demand / seconds,
                    (float)(Math.Max(0, native.TotalPowerTransfer - charge) / seconds), (float)(charge / seconds), (float)(discharge / seconds)));
            }
        }

        private int GroupIndex(PowerGroupServerState group)
        {
            if (_groupIndex.TryGetValue(group, out var index))
            {
                return index;
            }
            _groupIndex.Add(group, index = _groupSteps.Count);
            _groupSteps.Add(new GroupStep(group));
            return index;
        }

        private void AddOrdinary(PowerGroupServerState group, double energy, bool producer)
        {
            var index = GroupIndex(group);
            var step = _groupSteps[index];
            if (producer)
            {
                step.ManagedGeneration += energy;
            }
            else
            {
                step.ManagedDemand += energy;
            }
            _groupSteps[index] = step;
        }

        internal void Clear()
        {
            _parts.Clear();
            _groupIndex.Clear();
            _groupSteps.Clear();
            _ordered = null;
        }

        private sealed record Participant(PartInstance Instance, TrackedShipServer InitialShip, StatefulPart Native,
            ResourceComponent Component, IResourcePort Port)
        {
            internal TrackedShipServer Ship = InitialShip;
            internal PowerGroupServerState? Group;
            internal double StepEnergy;
            internal EntityPartSocket Address => new(Ship.Id, Native.Id, Port.Slot);
            internal bool Active => NativeResources.IsSimulated(Instance, Ship, Native);
        }

        private struct GroupStep
        {
            internal GroupStep(PowerGroupServerState native) =>
                (Native, NativeGeneration, NativeDemand) = (native, native.TotalPowerProductionCapacity, native.TotalPowerNeeded);
            internal PowerGroupServerState Native { get; }
            private float NativeGeneration { get; }
            private float NativeDemand { get; }
            internal double ManagedGeneration;
            internal double ManagedDemand;
            internal double StorageLimit;
            internal double OfferedStorage;
            internal float Generation => NativeGeneration + (float)ManagedGeneration;
            internal float Demand => NativeDemand + (float)ManagedDemand;
        }
    }
}
