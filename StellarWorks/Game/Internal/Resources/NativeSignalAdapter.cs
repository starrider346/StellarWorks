using Ships;
using Ships.Cables;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Model.Parts.StateTypes;
using StellarWorks.Gameplay;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal.Resources
{
    internal sealed class NativeSignalAdapter
    {
        private readonly WorldView _world;
        private readonly NativeNetworkTracker _topology;
        private readonly Action<IResourcePort, SignalInput, SignalReading> _changed;
        private readonly Dictionary<PartInstance, Participant> _parts = new();
        private readonly Dictionary<StatefulPart, Emitter> _emitters = new(NativeReference<StatefulPart>.Instance);
        private readonly Dictionary<EntityPartSocket, Emitter> _outputs = new();

        internal NativeSignalAdapter(WorldView world, NativeNetworkTracker topology, Action<IResourcePort, SignalInput, SignalReading> changed) =>
            (_world, _topology, _changed) = (world, topology, changed);

        internal void Register(PartInstance part, TrackedShipServer ship, StatefulPart native)
        {
            var input = part.Get<SignalInput>();
            var output = part.Get<SignalOutput>();
            if (input == null && output == null)
            {
                return;
            }
            var participant = new Participant(part, ship, native, input);
            _parts.Add(part, participant);
            if (output == null)
            {
                return;
            }
            var port = output.Port ?? throw new InvalidDataException($"Missing signal output '{output.SocketId}' on '{part.Definition.Id}'.");
            participant.Output = new Emitter(participant, output, port.Slot);
            _emitters.Add(native, participant.Output);
            _outputs.Add(participant.Address(port.Slot), participant.Output);
        }

        internal void Move(PartInstance part, TrackedShipServer ship)
        {
            if (!_parts.TryGetValue(part, out var participant))
            {
                return;
            }
            if (participant.Output is { } output)
            {
                _outputs.Remove(output.Address);
            }
            participant.Ship = ship;
            if (participant.Output is { } moved)
            {
                moved.Move();
                _outputs.Add(moved.Address, moved);
            }
        }

        internal void Remove(PartInstance part)
        {
            if (!_parts.Remove(part, out var participant) || participant.Output is not { } output)
            {
                return;
            }
            _emitters.Remove(participant.Native);
            _outputs.Remove(output.Address);
        }

        internal IStatefulPartState EmitterState(StatefulPart native) =>
            _emitters.TryGetValue(native, out var emitter) && emitter.Part.Active ? emitter : native.State;

        internal bool TryOutput(EntityPartSocket address, out double value)
        {
            value = 0;
            if (!_outputs.TryGetValue(address, out var emitter) || !emitter.Part.Active)
            {
                return false;
            }
            value = emitter.Component.Enabled ? emitter.Component.Value : 0;
            return true;
        }

        internal void Sample(ConnectionsServerTracker connections)
        {
            if (!_world.CanMutate)
            {
                return;
            }
            foreach (var participant in _parts.Values)
            {
                if (participant.Input is not { } input || input.Port is not { } port)
                {
                    continue;
                }
                var previous = input.Reading;
                var next = default(SignalReading);
                if (participant.Active && input.Enabled && port.IsConnected)
                {
                    var scalar = connections.GetSocketSignalValue(participant.Address(port.Slot));
                    if (double.IsFinite(scalar))
                    {
                        next = new SignalReading(true, scalar);
                    }
                }
                if (next == previous)
                {
                    continue;
                }
                input.Record(next);
                _changed(port, input, previous);
            }
            foreach (var (id, group) in connections.SignalConnectionGroups.ConnectionGroups)
            {
                if (_topology.Find(id) is not SignalNetworkView view)
                {
                    continue;
                }
                var sockets = group.Sockets.Keys.GetEnumerator();
                if (sockets.MoveNext())
                {
                    view.Record(connections.GetSocketSignalValue(sockets.Current));
                }
            }
        }

        internal void Clear()
        {
            _parts.Clear();
            _emitters.Clear();
            _outputs.Clear();
        }

        private sealed class Participant
        {
            internal Participant(PartInstance part, TrackedShipServer ship, StatefulPart native, SignalInput? input) =>
                (Part, Ship, Native, Input) = (part, ship, native, input);
            private PartInstance Part { get; }
            internal TrackedShipServer Ship;
            internal StatefulPart Native { get; }
            internal SignalInput? Input { get; }
            internal Emitter? Output { get; set; }
            internal bool Active => NativeResources.IsSimulated(Part, Ship, Native);
            internal EntityPartSocket Address(byte slot) => new(Ship.Id, Native.Id, slot);
        }

        private sealed class Emitter : IStatefulPartState, ISignalEmitterState
        {
            internal Emitter(Participant participant, SignalOutput component, byte slot) =>
                (Part, Component, EmissionSockets, Address) = (participant, component, new[] { slot }, participant.Address(slot));
            internal Participant Part { get; }
            internal SignalOutput Component { get; }
            internal EntityPartSocket Address { get; private set; }
            public byte[] EmissionSockets { get; }
            internal void Move() => Address = Part.Address(EmissionSockets[0]);
        }
    }
}
