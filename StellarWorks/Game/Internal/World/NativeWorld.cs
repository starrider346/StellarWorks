using System.Globalization;
using global::Core.Services;
using Players;
using Players.Interface.Model;
using Players.Services;
using Saving.Serialization.V15;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Placement;
using Ships.Interface.Model.State;
using Ships.Interface.Settings;
using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Game.Internal.Resources;
using StellarWorks.Persistence;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal
{
    internal readonly record struct PartAddress(uint Ship, ushort Part)
    {
        public override string ToString() => FormattableString.Invariant($"{Ship}/{Part}");
    }

    internal sealed partial class NativeWorld : IDisposable
    {
        private readonly WorldSession _world;
        private readonly NativePartFactory _factory;
        private readonly StellarWorks.Parts.ComponentRegistry _components;
        private readonly NativeEntities _views;
        private readonly Dictionary<uint, TrackedShipServer> _ships = new();
        private readonly Dictionary<PartAddress, Binding> _server = new();
        private readonly Dictionary<StatefulPart, Binding> _nativeParts = new(NativeReference<StatefulPart>.Instance);
        private readonly Dictionary<Guid, Binding> _byIdentity = new();
        private readonly Dictionary<int, TrackedPlayerServer> _playerConnections = new();
        private readonly Dictionary<string, EntityRow> _restoring;
        private readonly ILookup<Guid, ComponentRow> _stored;
        private readonly HashSet<StatefulPart> _removed = new(NativeReference<StatefulPart>.Instance);
        private readonly HashSet<Guid> _removedShips = new();
        private readonly HashSet<StatefulPart> _destroyed = new(NativeReference<StatefulPart>.Instance);
        private bool _loading = true;

        internal NativeWorld(WorldSession world, NativePartFactory factory, StellarWorks.Parts.ComponentRegistry components,
            GameplayServices gameplay)
        {
            (_world, _factory, _components) = (world, factory, components);
            Gameplay = gameplay;
            factory.Content.Open(world.View);
            Resources = new NativeResources(world.View, gameplay, factory);
            _views = new NativeEntities(world.View, gameplay) { Resources = Resources, Content = factory.Content };
            _restoring = world.Loaded.Entities.Where(row => row.Entity.Kind == EntityKind.Part)
                .ToDictionary(row => row.NativeKey ?? throw new InvalidDataException("A saved native part has no binding."), StringComparer.Ordinal);
            _stored = world.Loaded.Components.ToLookup(row => row.EntityId);
            world.Runtime.ReplicationChanged = NotifyDirty;
            world.View.NativePart = FindNativePart;
        }

        internal Guid Id => _world.Id;
        internal bool Authority => _world.Authority;
        internal bool IsSimulated(StellarWorks.Parts.PartContext part) => View.CanMutate &&
            _byIdentity.TryGetValue(part.Id, out var binding) && ReferenceEquals(binding.Instance.Context, part) &&
            BindingLive(binding) && NativeResources.IsSimulated(binding.Instance, binding.Ship, binding.Native);

        internal UnityEngine.Vector3 Thrust(IShipStateRead ship)
        {
            var force = UnityEngine.Vector3.zero;
            if (!View.CanMutate || !_ships.TryGetValue(ship.Id, out var tracked) ||
                (!ReferenceEquals(ship, tracked) && !ReferenceEquals(ship, tracked.State)))
            {
                return force;
            }
            foreach (var part in tracked.StatefulParts)
            {
                if (!_nativeParts.TryGetValue(part, out var binding) || !IsSimulated(binding.Instance.Context) ||
                    binding.Instance.Get<ThrustOutput>() is not { } output || output.Step != Resources.StepNumber)
                {
                    continue;
                }
                force -= part.Placement.UpOrientation.GetVector3() * output.ForceNewtons;
            }
            return force;
        }
        internal WorldView View => _world.View;
        internal GameplayServices Gameplay { get; }
        internal NativeResources Resources { get; }
        internal IPlayer? Builder { get; set; }
        internal bool Flushing { get; private set; }
        internal Action<PartAddress>? StateChanged { get; set; }
        internal Action<PartAddress, ushort, bool>? VisibilityChanged { get; set; }
        internal Action<PartAddress>? ServerRemoved { get; set; }

        internal void TrackShip(TrackedShipServer ship)
        {
            if (!Authority)
            {
                return;
            }
            if (_ships.TryGetValue(ship.Id, out var existing))
            {
                if (ReferenceEquals(existing, ship))
                {
                    return;
                }
                throw new InvalidOperationException($"Native ship ID {ship.Id} is already active.");
            }
            _ships.Add(ship.Id, ship);
            _views.TrackShip(ship, ShipIdentity(ship.Id).Entity.Id, _loading);
            ObserveShipParts(ship);
            if (!_loading)
            {
                _views.AnnounceShip(ship.State);
            }
        }

        internal void ObserveLoadedShip(TrackedShipServer ship)
        {
            if (_ships.TryGetValue(ship.Id, out var existing) && ReferenceEquals(existing, ship))
            {
                ObserveShipParts(ship);
            }
            else
            {
                TrackShip(ship);
            }
        }

        private void ObserveShipParts(TrackedShipServer ship)
        {
            foreach (var part in ship.StatefulParts)
            {
                if (_factory.TryGet(part.Settings, out var definition))
                {
                    ObserveExisting(ship, part, definition);
                }
                else
                {
                    TrackPart(ship.State, part, restoring: _loading, client: false);
                }
            }
        }

        internal void UntrackShip(ShipState state)
        {
            if (!_ships.TryGetValue(state.Id, out var ship) || !ReferenceEquals(ship.State, state))
            {
                return;
            }
            _ships.Remove(state.Id);
            foreach (var part in state.GetStatefulParts())
            {
                MarkRemoved(state, part, requireTracked: false);
            }
            _views.UntrackShip(state);
            if (_world.Entities.TryGet(EntityKind.Ship, Key(state.Id), out var entity))
            {
                _world.Entities.Update(entity with { NativeKey = null });
                _removedShips.Add(entity.Entity.Id);
            }
        }

        internal PendingPart? PreparePlacement(TrackedShipServer ship, PartSettings settings)
        {
            if (!_factory.TryGet(settings, out var native))
            {
                return null;
            }
            if (!Authority)
            {
                throw new InvalidOperationException("Custom native placement requires world authority.");
            }
            TrackShip(ship);
            var parent = ShipIdentity(ship.Id).Entity.Id;
            var row = _world.Entities.Create(EntityKind.Part, null, parent, native.Definition.Id);
            try
            {
                var instance = Construct(native, row, ship.Id);
                return new PendingPart(row, instance);
            }
            catch
            {
                _world.Entities.Remove(row.Entity.Id);
                _world.Storage.RemoveEntity(row.Entity.Id);
                throw;
            }
        }

        internal void FinishPlacement(TrackedShipServer ship, ushort id, PendingPart? pending)
        {
            if (!ship.TryGetStatefulPart(id, out var part))
            {
                if (pending != null)
                {
                    throw new InvalidOperationException($"Native placement did not return stateful part {ship.Id}/{id}.");
                }
                return;
            }
            var view = TrackPart(ship.State, part, restoring: _loading, client: false);
            if (pending != null)
            {
                Bind(ship, part, pending.Instance);
                var token = new PartAddress(ship.Id, part.Id);
                _world.Entities.Update(pending.Row with { NativeKey = token.ToString() });
                pending.Committed = true;
                AttachContext(view, pending.Instance);
                Resources.Power?.Register(pending.Instance, ship, part);
                Resources.Fluid?.Register(pending.Instance, ship, part);
                Resources.Signal?.Register(pending.Instance, ship, part);
                pending.Instance.Begin(loaded: false);
                NotifyDirty(pending.Instance);
            }
            if (!_loading && view != null && Gameplay.Placed.Any)
            {
                Gameplay.Placed.Publish(new PartPlacedEvent(View, view, Builder));
            }
        }

        internal void RollbackPlacement(PendingPart pending)
        {
            if (pending.Committed)
            {
                return;
            }
            pending.Instance.End(destroyed: false);
            _world.Entities.Remove(pending.Row.Entity.Id);
            _world.Storage.RemoveEntity(pending.Row.Entity.Id);
        }

        private void ObserveExisting(TrackedShipServer ship, StatefulPart part, NativePart native)
        {
            var view = TrackPart(ship.State, part, restoring: _loading, client: false);
            var address = new PartAddress(ship.Id, part.Id);
            if (_nativeParts.TryGetValue(part, out var binding))
            {
                _removed.Remove(part);
                if (binding.Address == address && ReferenceEquals(binding.Ship, ship))
                {
                    return;
                }
                _server.Remove(binding.Address);
                ServerRemoved?.Invoke(binding.Address);
                var row = _world.Entities.Get(binding.Instance.Id);
                var parent = ShipIdentity(ship.Id).Entity.Id;
                _world.Entities.Update(row with { Entity = row.Entity with { ParentId = parent }, NativeKey = address.ToString() });
                binding.Ship = ship;
                binding.Address = address;
                _server.Add(address, binding);
                binding.Instance.Context.NativeAddress = (address.Ship, address.Part);
                binding.Instance.Move(parent, ship.Id);
                Resources.Power?.Move(binding.Instance, ship);
                Resources.Fluid?.Move(binding.Instance, ship);
                Resources.Signal?.Move(binding.Instance, ship);
                return;
            }

            var shipId = ShipIdentity(ship.Id).Entity.Id;
            var loaded = _restoring.Remove(address.ToString(), out var restored);
            if (_loading && !loaded)
            {
                throw new InvalidDataException($"Native part '{native.Definition.Id}' at {address} has no matching StellarWorks snapshot.");
            }
            var rowToUse = loaded ? restored! :
                _world.Entities.Create(EntityKind.Part, address.ToString(), shipId, native.Definition.Id);
            if (rowToUse.Entity.ParentId != shipId || rowToUse.Entity.Content != native.Definition.Id)
            {
                throw new InvalidDataException($"Persistent part '{rowToUse.Entity.Id:N}' does not match native address '{address}'.");
            }

            var instance = Construct(native, rowToUse, ship.Id);
            Bind(ship, part, instance);
            AttachContext(view, instance);
            Resources.Power?.Register(instance, ship, part);
            Resources.Fluid?.Register(instance, ship, part);
            Resources.Signal?.Register(instance, ship, part);
            instance.Begin(loaded);
            NotifyDirty(instance);
        }

        internal void VerifyRestored()
        {
            if (_restoring.Count != 0)
            {
                throw new InvalidDataException($"The native world omitted {_restoring.Count} persisted StellarWorks parts.");
            }
            FlushLifecycle();
            Resources.RefreshTopology();
            _loading = false;
            View.MarkLoaded();
            _views.AnnounceRestored();
            Gameplay.Loaded.Publish(new WorldEvent(View));
        }

        internal bool AuthorizePlacement(FloatingPartPlacement placement, TrackedPlayerServer player, PartSettings settings,
            TrackedShipServer ship, string? nativeRejection)
        {
            if (!settings.IsStateful || (!Gameplay.BeforePlacement.Any && !Gameplay.PlacementRejected.Any))
            {
                return nativeRejection == null;
            }
            var view = _views.FindShip(ship.State);
            if (view == null)
            {
                Gameplay.Log($"Rejected a floating build because native ship {ship.Id} has no tracked entity handle.");
                return false;
            }
            var request = new PlacementRequest(View, view, _views.FindPlayer(player), DefinitionId(settings), NativeEntities.Convert(placement.LocalPosition));
            if (nativeRejection == null)
            {
                Gameplay.BeforePlacement.Publish(request);
            }
            var rejection = nativeRejection == null ? request.Rejection : new PlacementRejection(null, nativeRejection);
            if (rejection == null)
            {
                return true;
            }
            Gameplay.PlacementRejected.Publish(new PlacementRejectedEvent(request, rejection));
            return false;
        }

        internal IPlayer? FindPlayer(TrackedPlayer player) => _views.FindPlayer(player);
        internal IPlayer? FindPlayerByConnection(int connection) =>
            _playerConnections.TryGetValue(connection, out var player) && player.ConnectionId == connection ? FindPlayer(player) : null;

        internal PartInteractedEvent CreateInteractionEvent(IPart part, out TrackedPlayerLocalClient? local)
        {
            local = ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer;
            IPlayer? player = null;
            if (local != null)
            {
                player = Authority ? FindPlayerByConnection(local.ConnectionId) : FindPlayer(local);
            }
            return new PartInteractedEvent(View, part, player);
        }

        private ContentId DefinitionId(PartSettings settings) => _factory.TryGet(settings, out var native)
            ? native.Definition.Id : new ContentId("native", settings.id.ToString(CultureInfo.InvariantCulture));

        private PartView? TrackPart(ShipState state, StatefulPart part, bool restoring, bool client)
        {
            var definition = DefinitionId(part.Settings);
            return _views.TrackPart(state, part, definition, definition.Owner != "native", restoring, client);
        }

        private void AttachContext(PartView? view, PartInstance instance)
        {
            if (view == null)
            {
                return;
            }
            view.SetPersistentId(instance.Id);
            view.Attach(instance.Context);
            instance.Context.Resources = view.Resources;
            instance.Context.Entity = view;
            if (instance.Authority && instance.Definition.HasNativeStorage && _byIdentity.TryGetValue(instance.Id, out var binding))
            {
                instance.Context.Inventory = new NativePartStorage(View, Gameplay, _factory.Content, view,
                binding.Native, () => binding.Instance.Active && BindingLive(binding) ? binding.Ship : null);
            }
        }

        private PartInstance Construct(NativePart native, EntityRow row, uint group) =>
            new(_world.Runtime, _components, native.Definition, native.Geometry, row.Entity.Id,
                row.Entity.ParentId!.Value, group, true, _stored[row.Entity.Id]);

        private void Bind(TrackedShipServer ship, StatefulPart part, PartInstance instance)
        {
            var address = new PartAddress(ship.Id, part.Id);
            if (_server.TryGetValue(address, out var old) && _removed.Remove(old.Native))
            {
                RemoveBinding(old);
            }
            var binding = new Binding(ship, part, address, instance);
            _server.Add(address, binding);
            _nativeParts.Add(part, binding);
            _byIdentity.Add(instance.Id, binding);
            instance.Context.NativeAddress = (address.Ship, address.Part);
        }

        private void NotifyDirty(PartInstance instance)
        {
            if (_byIdentity.TryGetValue(instance.Id, out var binding))
            {
                StateChanged?.Invoke(binding.Address);
            }
        }

        internal void MarkRemoved(ShipState state, StatefulPart part, bool requireTracked = true)
        {
            if (requireTracked)
            {
                _views.MarkRemoved(state, part);
            }
            if (_nativeParts.TryGetValue(part, out var binding) && ReferenceEquals(binding.Ship.State, state) &&
                (!requireTracked || _ships.ContainsKey(state.Id)))
            {
                _removed.Add(part);
            }
        }

        internal void MarkDestroyed(StatefulPart part)
        {
            if (_removed.Contains(part))
            {
                _destroyed.Add(part);
            }
            _views.MarkDestroyed(part);
        }

        internal void FlushLifecycle()
        {
            if (Flushing || View.State is WorldState.Unloading or WorldState.Unloaded)
            {
                return;
            }
            Flushing = true;
            try
            {
                if (_removed.Count != 0)
                {
                    var batch = _removed.ToArray();
                    _removed.Clear();
                    foreach (var part in batch)
                    {
                        if (_nativeParts.TryGetValue(part, out var binding))
                        {
                            RemoveBinding(binding);
                        }
                    }
                }
                foreach (var ship in _removedShips)
                {
                    _world.Storage.RemoveEntity(ship);
                    _world.Entities.Remove(ship);
                }
                _removedShips.Clear();
                _views.Flush();
            }
            finally
            {
                Flushing = false;
            }
        }

        private void RemoveBinding(Binding binding)
        {
            _server.Remove(binding.Address);
            _nativeParts.Remove(binding.Native);
            _byIdentity.Remove(binding.Instance.Id);
            Resources.Power?.Remove(binding.Instance);
            Resources.Fluid?.Remove(binding.Instance);
            Resources.Signal?.Remove(binding.Instance);
            binding.Instance.End(_destroyed.Remove(binding.Native));
            _world.Storage.RemoveEntity(binding.Instance.Id);
            _world.Entities.Remove(binding.Instance.Id);
            ServerRemoved?.Invoke(binding.Address);
        }

        internal void ObservePlayer(PlayerStateSnapshot player) => PlayerIdentity(player.Id, player.SteamUserId);

        internal void TrackPlayer(TrackedPlayerServer player)
        {
            if (player.ConnectionId >= 0)
            {
                _playerConnections[player.ConnectionId] = player;
            }
            _views.TrackPlayer(player, PlayerIdentity(player.Id, player.SteamUserId), () => player.Position);
        }

        internal void UntrackPlayer(TrackedPlayer player)
        {
            if (Authority)
            {
                foreach (var pair in _playerConnections)
                {
                    if (!ReferenceEquals(pair.Value, player))
                    {
                        continue;
                    }
                    _playerConnections.Remove(pair.Key);
                    break;
                }
            }
            if (View.State != WorldState.Unloading)
            {
                _views.UntrackPlayer(player);
            }
        }

        private Guid PlayerIdentity(uint native, ulong steam)
        {
            var key = steam == 0 ? "local:" + Key(native) : "steam:" + steam.ToString(CultureInfo.InvariantCulture);
            return (_world.Entities.TryGet(EntityKind.Player, key, out var known) ?
                known : _world.Entities.Create(EntityKind.Player, key)).Entity.Id;
        }

        private EntityRow ShipIdentity(uint ship)
        {
            var key = Key(ship);
            return _world.Entities.TryGet(EntityKind.Ship, key, out var row) ? row :
                _world.Entities.Create(EntityKind.Ship, key);
        }

        internal WorldSnapshot Capture(SerializableGameWorld native)
        {
            if (!Authority)
            {
                throw new InvalidOperationException("Only the authoritative world can be captured.");
            }
            var parts = new List<ComponentRow>();
            var expected = new HashSet<PartAddress>();
            foreach (var ship in native.ships)
            {
                ShipIdentity(ship.id);
                if (ship.statefulFloatingParts != null)
                {
                    foreach (var part in ship.statefulFloatingParts)
                    {
                        Record(ship.id, part.id, part.settingsId);
                    }
                }

                if (ship.statefulHullParts != null)
                {
                    foreach (var part in ship.statefulHullParts)
                    {
                        Record(ship.id, part.id, part.settingsId);
                    }
                }
            }
            if (expected.Count != _server.Count)
            {
                throw new InvalidDataException("Native save and authoritative StellarWorks part indexes disagree.");
            }
            foreach (var player in native.players)
            {
                PlayerIdentity(player.id, player.steamUserId);
            }
            return new WorldSnapshot(_world.Storage.Capture(), _world.Entities.Rows.ToArray(), parts, _factory.Content.Mappings.Rows);

            void Record(uint ship, ushort part, ushort settings)
            {
                if (!_factory.Settings.ContainsKey(settings))
                {
                    return;
                }
                var address = new PartAddress(ship, part);
                if (!expected.Add(address) || !_server.TryGetValue(address, out var binding) || binding.Native.Settings.id != settings)
                {
                    throw new InvalidDataException($"Native save contains an untracked StellarWorks part ({address}).");
                }
                parts.AddRange(binding.Instance.Capture());
            }
        }

        internal bool HasManagedPart(PartAddress address, ushort settings) =>
            _server.TryGetValue(address, out var binding) && binding.Native.Settings.id == settings && BindingLive(binding);

        internal IPart? FindLocalInteraction(PartAddress address, PartSettings settings)
        {
            if (View.State != WorldState.Loaded || !_visuals.TryGetValue(address, out var visual) ||
                !ReferenceEquals(visual.Native.Settings, settings))
            {
                return null;
            }
            if (Authority)
            {
                return _server.TryGetValue(address, out var binding) && BindingLive(binding) &&
                ReferenceEquals(binding.Native.Settings, settings) ? _views.FindPart(binding.Native) : null;
            }
            return _clientShips.TryGetValue(address.Ship, out var ship) && ship.TryGetStatefulPart(address.Part, out var part) &&
                ReferenceEquals(part.Settings, settings) ? _views.FindPart(part) : null;
        }

        private bool BindingLive(Binding binding) => !_removed.Contains(binding.Native);

        private StellarWorks.Parts.PartContext? FindNativePart(uint ship, ushort part, ComponentRole role)
        {
            var address = new PartAddress(ship, part);
            return role switch
            {
                ComponentRole.Authority when _server.TryGetValue(address, out var binding) &&
                    BindingLive(binding) && binding.Instance.Active => binding.Instance.Context,
                ComponentRole.Visual when _visuals.TryGetValue(address, out var visual) &&
                    visual.Instance is { Active: true } instance => instance.Context,
                _ => null
            };
        }

        internal bool TryFrame(PartAddress address, ushort settings, out ReplicatedPart frame)
        {
            if (_server.TryGetValue(address, out var binding) && binding.Native.Settings.id == settings && BindingLive(binding))
            {
                frame = binding.Instance.ReadFrame();
                return true;
            }

            frame = null!;
            return false;
        }

        internal bool TryFrame(PartAddress address, out ushort? settings, out ReplicatedPart frame)
        {
            if (_server.TryGetValue(address, out var binding) && BindingLive(binding))
            {
                settings = binding.Native.Settings.id;
                frame = binding.Instance.ReadFrame();
                return true;
            }

            settings = null;
            frame = null!;
            return false;
        }

        internal void Tick(bool authority, uint ship, float delta) => _world.Runtime.Tick(authority, ship, delta);
        private static string Key(uint value) => value.ToString(CultureInfo.InvariantCulture);

        public void Dispose()
        {
            Resources.Dispose();
            _world.Runtime.ReplicationChanged = null;
            View.NativePart = null;
            _visuals.Clear();
            _nativeParts.Clear();
            _server.Clear();
            _byIdentity.Clear();
            _playerConnections.Clear();
            _ships.Clear();
            _clientShips.Clear();
            _removed.Clear();
            _removedShips.Clear();
            _destroyed.Clear();
        }

        internal sealed record PendingPart(EntityRow Row, PartInstance Instance)
        {
            internal bool Committed { get; set; }
        }

        private sealed class Binding
        {
            internal Binding(TrackedShipServer ship, StatefulPart native, PartAddress address, PartInstance instance) =>
                (Ship, Native, Address, Instance) = (ship, native, address, instance);
            internal TrackedShipServer Ship { get; set; }
            internal StatefulPart Native { get; }
            internal PartAddress Address { get; set; }
            internal PartInstance Instance { get; }
        }

    }
}
