using Players;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using StellarWorks.Gameplay;
using StellarWorks.Persistence;
using StellarWorks.Parts;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NativeWorld
    {
        private readonly Dictionary<uint, TrackedShipClient> _clientShips = new();
        private readonly Dictionary<PartAddress, VisualPart> _visuals = new();

        internal void FinishRemoteLoad()
        {
            Resources.RefreshTopology();
            View.MarkLoaded();
            Gameplay.Loaded.Publish(new WorldEvent(View));
        }

        internal void TrackClientPlayer(TrackedPlayer player, Func<UnityEngine.Vector3> position) =>
            _views.TrackPlayer(player, null, position);

        internal void VisualAdded(uint ship, StatefulPart part, Transform root)
        {
            if (!_factory.TryGet(part.Settings, out var native))
            {
                return;
            }
            var address = new PartAddress(ship, part.Id);
            VisualRemoved(address);
            _visuals.Add(address, new VisualPart(native, root));
            VisibilityChanged?.Invoke(address, part.Settings.id, true);
        }

        internal void VisualRemoved(PartAddress address)
        {
            if (!_visuals.Remove(address, out var visual))
            {
                return;
            }
            visual.Instance?.End(destroyed: false);
            VisibilityChanged?.Invoke(address, visual.Native.Settings.id, false);
        }

        internal void ClearVisualFrame(PartAddress address)
        {
            if (!_visuals.TryGetValue(address, out var visual) || visual.Instance == null)
            {
                return;
            }
            visual.Instance.End(destroyed: false);
            visual.Instance = null;
            if (_clientShips.TryGetValue(address.Ship, out var ship) && ship.TryGetStatefulPart(address.Part, out var native))
            {
                _views.FindPart(native)?.Attach(null);
            }
        }

        internal void DropVisualShip(uint ship)
        {
            foreach (var address in _visuals.Keys.Where(address => address.Ship == ship).ToArray())
            {
                VisualRemoved(address);
            }
        }

        internal void TrackClientShip(TrackedShipClient ship)
        {
            if (_clientShips.TryGetValue(ship.Id, out var current))
            {
                if (ReferenceEquals(current, ship))
                {
                    return;
                }
                UntrackClientShip(current);
            }
            _clientShips.Add(ship.Id, ship);
            _views.TrackShip(ship, null, restoring: false);
            _views.AnnounceShip(ship.State);
            foreach (var part in ship.StatefulParts)
            {
                TrackClientPart(ship.State, part);
            }
        }

        internal void UntrackClientShip(TrackedShipClient ship)
        {
            if (!_clientShips.TryGetValue(ship.Id, out var current) || !ReferenceEquals(current, ship))
            {
                return;
            }
            _clientShips.Remove(ship.Id);
            _views.UntrackShip(ship.State);
        }

        internal void TrackClientPart(ShipState state, StatefulPart part) => TrackPart(state, part, restoring: false, client: true);

        internal void ApplyFrame(PartAddress address, ushort settings, ReplicatedPart frame)
        {
            if (!_visuals.TryGetValue(address, out var visual) || settings != visual.Native.Settings.id)
            {
                return;
            }
            var view = !Authority && _clientShips.TryGetValue(address.Ship, out var ship) &&
                ship.TryGetStatefulPart(address.Part, out var native) ? _views.FindPart(native) : null;
            if (view?.PersistentId is { } id && id != frame.Id)
            {
                return;
            }
            var existing = visual.Instance;
            if (existing != null && (existing.Id != frame.Id || existing.ShipId != frame.Ship))
            {
                existing.End(destroyed: false);
                visual.Instance = null;
            }

            if (visual.Instance == null)
            {
                var newInstance = new PartInstance(_world.Runtime, _components, visual.Native.Definition,
                    visual.Native.Geometry, frame.Id, frame.Ship, address.Ship, false,
                    Array.Empty<ComponentRow>());
                try
                {
                    newInstance.Context.VisualRoot = visual.Root;
                    newInstance.Context.NativeAddress = (address.Ship, address.Part);
                    newInstance.ApplyFrame(frame);
                    visual.Instance = newInstance;
                    AttachContext(view, newInstance);
                    if (Authority && _server.TryGetValue(address, out var binding))
                    {
                        newInstance.Context.Resources = binding.Instance.Context.Resources;
                    }
                    newInstance.Begin(loaded: true);
                }
                catch
                {
                    newInstance.End(destroyed: false);
                    throw;
                }
            }
            else
            {
                AttachContext(view, existing!);
                visual.Instance.ApplyFrame(frame);
            }
        }

        private sealed record VisualPart(NativePart Native, Transform Root)
        {
            internal PartInstance? Instance { get; set; }
        }
    }
}
