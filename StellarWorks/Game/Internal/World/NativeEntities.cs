using System.Runtime.CompilerServices;
using Players;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Placement;
using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Game.Internal.Resources;
using StellarWorks.Parts;
using Vector3 = System.Numerics.Vector3;

namespace StellarWorks.Game.Internal
{
    internal sealed class NativeReference<T> : IEqualityComparer<T> where T : class
    {
        internal static readonly NativeReference<T> Instance = new();
        public bool Equals(T? first, T? second) => ReferenceEquals(first, second);
        public int GetHashCode(T value) => RuntimeHelpers.GetHashCode(value);
    }

    internal sealed class NativeEntities
    {
        private readonly WorldView _world;
        private readonly GameplayServices _gameplay;
        private readonly Dictionary<ShipState, ShipEntry> _ships = new(NativeReference<ShipState>.Instance);
        private readonly Dictionary<StatefulPart, PartEntry> _parts = new(NativeReference<StatefulPart>.Instance);
        private readonly Dictionary<TrackedPlayer, PlayerView> _players = new(NativeReference<TrackedPlayer>.Instance);
        private readonly Dictionary<StatefulPart, bool> _removed = new(NativeReference<StatefulPart>.Instance);
        private readonly List<ShipEntry> _departing = new();
        private readonly List<ShipView> _loadedShips = new();
        private readonly List<PartView> _loadedParts = new();

        internal NativeEntities(WorldView world, GameplayServices gameplay) => (_world, _gameplay) = (world, gameplay);
        internal NativeResources Resources { private get; init; } = null!;
        internal NativeContent Content { private get; init; } = null!;

        internal ShipView? FindShip(ShipState state) => _ships.TryGetValue(state, out var ship) ? ship.View : null;
        internal PartView? FindPart(StatefulPart native) => _parts.TryGetValue(native, out var part) ? part.View : null;
        internal PlayerView? FindPlayer(TrackedPlayer native) => _players.TryGetValue(native, out var player) ? player : null;

        internal void TrackShip(TrackedShip ship, Guid? persistentId, bool restoring)
        {
            if (_ships.ContainsKey(ship.State))
            {
                return;
            }
            var view = _world.AddShip(persistentId, () => new ShipReading(Convert(ship.Position), ship.Mass, ship.PartCount));
            _ships.Add(ship.State, new ShipEntry(view));
            if (restoring)
            {
                _loadedShips.Add(view);
            }
        }

        internal void AnnounceShip(ShipState state)
        {
            if (_gameplay.ShipTracked.Any && FindShip(state) is { } view)
            {
                _gameplay.ShipTracked.Publish(new ShipTrackedEvent(_world, view, IsRestoration: false));
            }
        }

        internal void UntrackShip(ShipState state)
        {
            if (!_ships.Remove(state, out var ship))
            {
                return;
            }
            foreach (var native in ship.Parts)
            {
                Resources.Suspend(_parts[native].View);
            }
            _departing.Add(ship);
        }

        internal PartView? TrackPart(ShipState state, StatefulPart part, ContentId definition, bool custom, bool restoring, bool client)
        {
            if (part.Placement is not FloatingPartPlacement || !_ships.TryGetValue(state, out var ship))
            {
                return null;
            }
            if (_parts.TryGetValue(part, out var old))
            {
                _removed.Remove(part);
                old.Ship.Parts.Remove(part);
                ship.Parts.Add(part);
                old.View.Move(ship.View);
                _parts[part] = new PartEntry(ship, old.View);
                Resources.Track(old.View, part, state.Id);
                return old.View;
            }
            var view = _world.AddPart(ship.View, definition, custom, () => Convert(part.Placement.LocalPosition));
            ship.Parts.Add(part);
            _parts.Add(part, new PartEntry(ship, view));
            Resources.Track(view, part, state.Id);
            if (restoring)
            {
                _loadedParts.Add(view);
            }
            if (client && _gameplay.Observed.Any)
            {
                _gameplay.Observed.Publish(new PartEvent(_world, view));
            }
            return view;
        }

        internal void MarkRemoved(ShipState state, StatefulPart native)
        {
            if (_parts.TryGetValue(native, out var part) &&
                ReferenceEquals(FindShip(state), part.Ship.View))
            {
                _removed.TryAdd(native, false);
                Resources.Suspend(part.View);
            }
        }

        internal void MarkDestroyed(StatefulPart native)
        {
            if (_parts.ContainsKey(native))
            {
                _removed[native] = true;
            }
        }

        internal void Flush()
        {
            if (_removed.Count != 0)
            {
                var ended = _removed.ToArray();
                _removed.Clear();
                foreach (var (native, lethal) in ended)
                {
                    if (!_parts.TryGetValue(native, out var entry))
                    {
                        continue;
                    }
                    InvalidatePart(native, entry);
                    if (_world.Role == SessionRole.Client)
                    {
                        if (_gameplay.ObservationEnded.Any)
                        {
                            _gameplay.ObservationEnded.Publish(new PartEvent(_world, entry.View));
                        }
                    }
                    else if (_world.State == WorldState.Loaded)
                    {
                        if (lethal && _gameplay.Destroyed.Any)
                        {
                            _gameplay.Destroyed.Publish(new PartEvent(_world, entry.View));
                        }
                        if (_gameplay.Removed.Any)
                        {
                            _gameplay.Removed.Publish(new PartEvent(_world, entry.View));
                        }
                    }
                }
            }
            foreach (var ship in _departing)
            {
                foreach (var part in ship.Parts.ToArray())
                {
                    var entry = _parts[part];
                    InvalidatePart(part, entry);
                    if (_world.Role == SessionRole.Client && _gameplay.ObservationEnded.Any)
                    {
                        _gameplay.ObservationEnded.Publish(new PartEvent(_world, entry.View));
                    }
                }
                _world.Remove(ship.View);
                if (_gameplay.ShipUntracked.Any)
                {
                    _gameplay.ShipUntracked.Publish(new ShipUntrackedEvent(_world, ship.View));
                }
            }
            _departing.Clear();
        }

        private void InvalidatePart(StatefulPart part, PartEntry entry)
        {
            Resources.Untrack(entry.View);
            _parts.Remove(part);
            entry.Ship.Parts.Remove(part);
            _world.Remove(entry.View);
        }

        internal void AnnounceRestored()
        {
            if (_gameplay.ShipTracked.Any)
            {
                foreach (var ship in _loadedShips)
                {
                    if (ship.IsValid)
                    {
                        _gameplay.ShipTracked.Publish(new ShipTrackedEvent(_world, ship, IsRestoration: true));
                    }
                }
            }
            if (_gameplay.PartLoaded.Any)
            {
                foreach (var part in _loadedParts)
                {
                    if (part.IsValid)
                    {
                        _gameplay.PartLoaded.Publish(new PartEvent(_world, part));
                    }
                }
            }
            _loadedShips.Clear();
            _loadedParts.Clear();
        }

        internal void TrackPlayer(TrackedPlayer player, Guid? persistentId, Func<UnityEngine.Vector3> position)
        {
            if (_players.ContainsKey(player))
            {
                return;
            }
            var view = _world.AddPlayer(persistentId, () => new PlayerReading(player.Name, Convert(position())));
            view.Inventory = NativeInventory.ForPlayer(_world, _gameplay, Content, view, player);
            _players.Add(player, view);
            if (_gameplay.PlayerTracked.Any)
            {
                _gameplay.PlayerTracked.Publish(new PlayerEvent(_world, view));
            }
        }

        internal void UntrackPlayer(TrackedPlayer player)
        {
            if (!_players.Remove(player, out var view))
            {
                return;
            }
            _world.Remove(view);
            if (_gameplay.PlayerUntracked.Any)
            {
                _gameplay.PlayerUntracked.Publish(new PlayerEvent(_world, view));
            }
        }

        internal static Vector3 Convert(UnityEngine.Vector3 vector) => new(vector.x, vector.y, vector.z);

        private sealed record ShipEntry(ShipView View)
        {
            internal HashSet<StatefulPart> Parts { get; } = new(NativeReference<StatefulPart>.Instance);
        }
        private sealed record PartEntry(ShipEntry Ship, PartView View);
    }
}
