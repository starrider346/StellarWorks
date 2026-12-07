using System.Numerics;
using StellarWorks.API;
using StellarWorks.Industry;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Gameplay
{
    /// <summary>Identifies the local peer's role in a world session.</summary>
    public enum SessionRole
    {
        /// <summary>Hosts the authoritative simulation and owns the world save.</summary>
        Authority,

        /// <summary>Observes a world hosted by another peer.</summary>
        Client
    }
    /// <summary>Describes the current stage of a world session.</summary>
    public enum WorldState
    {
        /// <summary>The session is restoring or receiving its initial state.</summary>
        Opening,

        /// <summary>The session has finished loading and is active.</summary>
        Loaded,

        /// <summary>The session is shutting down.</summary>
        Unloading,

        /// <summary>The session has closed and its live entities are invalid.</summary>
        Unloaded
    }

    /// <summary>Identifies a tracked entity within one world session.</summary>
    /// <param name="SessionId">The ID of the session that issued the handle.</param>
    /// <param name="Serial">The sequence number assigned to the entity in that session.</param>
    public readonly record struct EntityHandle(Guid SessionId, long Serial);

    /// <summary>Provides access to a live world session and its tracked entities.</summary>
    /// <remarks>Read live world state on the game thread. Use <see cref="SessionId"/> when caching session-scoped entity handles.</remarks>
    public interface IWorld
    {
        /// <summary>Gets the persistent identity of the world.</summary>
        Guid Id { get; }
        /// <summary>Gets the transient identity of this opening of the world.</summary>
        Guid SessionId { get; }
        /// <summary>Gets this peer's role in the session.</summary>
        SessionRole Role { get; }
        /// <summary>Gets the session's current lifecycle state.</summary>
        WorldState State { get; }
        /// <summary>Gets a read-only snapshot of the ships currently tracked by this peer.</summary>
        IReadOnlyList<IShip> Ships { get; }
        /// <summary>Gets a read-only snapshot of the players currently tracked by this peer.</summary>
        IReadOnlyList<IPlayer> Players { get; }
        /// <summary>Gets the resource network views for this world.</summary>
        WorldResources Resources { get; }
        /// <summary>Queries whether the technology is currently researched.</summary>
        /// <param name="technology">The native or registered technology ID.</param>
        /// <returns>The research state, or <see langword="null"/> when it is unavailable.</returns>
        bool? IsResearched(ContentId technology);
        /// <summary>Resolves a handle to a tracked ship in this session.</summary>
        /// <param name="handle">The ship's session-scoped handle.</param>
        /// <returns>The tracked ship, or <see langword="null"/> if no ship matches.</returns>
        IShip? FindShip(EntityHandle handle);
        /// <summary>Resolves a handle to a tracked part in this session.</summary>
        /// <param name="handle">The part's session-scoped handle.</param>
        /// <returns>The tracked part, or <see langword="null"/> if no part matches.</returns>
        IPart? FindPart(EntityHandle handle);
        /// <summary>Resolves a handle to a tracked player in this session.</summary>
        /// <param name="handle">The player's session-scoped handle.</param>
        /// <returns>The tracked player, or <see langword="null"/> if no player matches.</returns>
        IPlayer? FindPlayer(EntityHandle handle);
    }

    /// <summary>Represents an entity tracked within a world session.</summary>
    /// <remarks>Read live entity data on the game thread while <see cref="IsValid"/> is <see langword="true"/>.</remarks>
    public interface IGameEntity
    {
        /// <summary>Gets the entity's session-scoped handle.</summary>
        EntityHandle Handle { get; }
        /// <summary>Gets the saved entity ID when one has been assigned.</summary>
        Guid? PersistentId { get; }
        /// <summary>Gets the role of the world session that exposes this entity.</summary>
        SessionRole Role { get; }
        /// <summary>Gets whether the entity is still tracked by the session.</summary>
        bool IsValid { get; }
    }

    /// <summary>Represents a ship tracked by the world session.</summary>
    public interface IShip : IGameEntity
    {
        /// <summary>Gets the ship's current position in world coordinates.</summary>
        Vector3 Position { get; }
        /// <summary>Gets the ship's current mass in game units.</summary>
        float Mass { get; }
        /// <summary>Gets the native number of parts on the ship.</summary>
        int PartCount { get; }
        /// <summary>Gets a read-only snapshot of the parts currently tracked on the ship.</summary>
        IReadOnlyList<IPart> Parts { get; }
    }

    /// <summary>Represents a tracked part placed on a ship.</summary>
    public interface IPart : IGameEntity
    {
        /// <summary>Gets the ship that owns this part.</summary>
        IShip Ship { get; }
        /// <summary>Gets the native or registered definition ID of the part.</summary>
        ContentId DefinitionId { get; }
        /// <summary>Gets whether this part uses a StellarWorks part definition.</summary>
        bool IsCustom { get; }
        /// <summary>Gets the part position relative to the ship.</summary>
        Vector3 LocalPosition { get; }
        /// <summary>Gets the resource ports and connections available to the part.</summary>
        PartResources Resources { get; }
        /// <summary>Gets the active custom part context, if present on this peer.</summary>
        PartContext? Custom { get; }
    }

    /// <summary>Represents a player tracked by the world session.</summary>
    public interface IPlayer : IGameEntity
    {
        /// <summary>Gets the player's inventory, if exposed on this peer.</summary>
        IInventory? Inventory { get; }
        /// <summary>Gets the player's current display name.</summary>
        string Name { get; }
        /// <summary>Gets the player's current position in world coordinates.</summary>
        Vector3 Position { get; }
    }

    /// <summary>Provides access to the current StellarWorks world and native part bindings.</summary>
    public sealed class ModWorld
    {
        private readonly Core.Framework _framework;
        internal ModWorld(Core.Framework framework) => _framework = framework;

        /// <summary>Gets the current world, or <see langword="null"/> when no session is open.</summary>
        /// <exception cref="InvalidOperationException">The call is on a thread other than the game thread.</exception>
        public IWorld? Current
        {
            get
            {
                _framework.CheckThread();
                return _framework.World?.View;
            }
        }

        /// <summary>Resolves the current part context for a native address and component role.</summary>
        /// <param name="shipId">The native ship ID.</param>
        /// <param name="partId">The native part ID on that ship.</param>
        /// <param name="role">The type of part instance to look up.</param>
        /// <returns>The matching context, or <see langword="null"/> if no match is available.</returns>
        /// <exception cref="InvalidOperationException">The call is on a thread other than the game thread.</exception>
        public PartContext? FindNativePart(uint shipId, ushort partId, ComponentRole role)
        {
            _framework.CheckThread();
            var view = _framework.World?.View;
            return view?.State is WorldState.Opening or WorldState.Loaded ? view.NativePart?.Invoke(shipId, partId, role) : null;
        }
    }

    internal sealed class WorldView : IWorld
    {
        private readonly Action _checkThread;
        private readonly EntityIndex<IShip> _ships = new();
        private readonly EntityIndex<IPart> _parts = new();
        private readonly EntityIndex<IPlayer> _players = new();
        private long _sequence;
        private int _policyDepth;

        internal WorldView(Guid id, bool authority, Action checkThread)
        {
            Id = id;
            Role = authority ? SessionRole.Authority : SessionRole.Client;
            _checkThread = checkThread;
            Resources = new WorldResources(this);
        }

        public Guid Id { get; }
        public Guid SessionId { get; } = Guid.NewGuid();
        public SessionRole Role { get; }
        public WorldState State { get; private set; } = WorldState.Opening;
        public IReadOnlyList<IShip> Ships
        {
            get
            {
                CheckThread();
                return _ships.Snapshot;
            }
        }
        public IReadOnlyList<IPlayer> Players
        {
            get
            {
                CheckThread();
                return _players.Snapshot;
            }
        }
        public WorldResources Resources { get; }
        public bool? IsResearched(ContentId technology)
        {
            CheckThread();
            return State is WorldState.Opening or WorldState.Loaded ? ResearchState?.Invoke(technology) : null;
        }
        public IShip? FindShip(EntityHandle handle)
        {
            CheckThread();
            return _ships.Find(handle);
        }
        public IPart? FindPart(EntityHandle handle)
        {
            CheckThread();
            return _parts.Find(handle);
        }
        public IPlayer? FindPlayer(EntityHandle handle)
        {
            CheckThread();
            return _players.Find(handle);
        }

        internal RegistrationScope Scope { get; } = new();
        internal Func<ContentId, bool?>? ResearchState { get; set; }
        internal Func<ContentId, int>? NativeStackLimit { get; set; }
        internal Func<uint, ushort, ComponentRole, PartContext?>? NativePart { get; set; }
        internal bool Saving { get; set; }
        internal bool InPolicy => _policyDepth != 0;
        internal bool CanMutate => Role == SessionRole.Authority && State == WorldState.Loaded && !Saving && !InPolicy;
        internal void CheckThread() => _checkThread();
        internal void EnterPolicy() => _policyDepth++;
        internal void ExitPolicy() => _policyDepth--;

        internal void MarkLoaded()
        {
            if (State != WorldState.Opening)
            {
                throw new InvalidOperationException("The world is not opening.");
            }
            State = WorldState.Loaded;
        }

        internal void MarkUnloading() => State = WorldState.Unloading;

        internal ShipView AddShip(Guid? persistentId, Func<ShipReading> read)
        {
            var ship = new ShipView(this, Next(), persistentId, read);
            _ships.Add(ship);
            return ship;
        }

        internal PartView AddPart(ShipView ship, ContentId definition, bool isCustom, Func<Vector3> read)
        {
            var part = new PartView(this, Next(), ship, definition, isCustom, read);
            _parts.Add(part);
            ship.Add(part);
            return part;
        }

        internal PlayerView AddPlayer(Guid? persistentId, Func<PlayerReading> read)
        {
            var player = new PlayerView(this, Next(), persistentId, read);
            _players.Add(player);
            return player;
        }

        internal void Remove(ShipView ship)
        {
            foreach (var part in ship.Parts)
            {
                Remove((PartView)part);
            }
            _ships.Remove(ship);
            ship.Invalidate();
        }

        internal void Remove(PartView part)
        {
            part.Parent.Remove(part);
            _parts.Remove(part);
            part.Invalidate();
        }

        internal void Remove(PlayerView player)
        {
            _players.Remove(player);
            player.Invalidate();
        }

        internal void Close()
        {
            Resources.Clear();
            foreach (var ship in _ships.Snapshot)
            {
                Remove((ShipView)ship);
            }
            foreach (var player in _players.Snapshot)
            {
                Remove((PlayerView)player);
            }
            Scope.Close();
            State = WorldState.Unloaded;
        }

        internal EntityHandle Next() => new(SessionId, checked(++_sequence));
    }

    internal sealed class EntityIndex<T> where T : class, IGameEntity
    {
        private readonly Dictionary<EntityHandle, T> _items = new();
        private IReadOnlyList<T>? _snapshot;

        internal IReadOnlyList<T> Snapshot => _snapshot ??= Array.AsReadOnly(_items.Values.ToArray());
        internal T? Find(EntityHandle id) => _items.TryGetValue(id, out var item) ? item : null;
        internal void Add(T entity)
        {
            _items.Add(entity.Handle, entity);
            _snapshot = null;
        }
        internal void Remove(T entity)
        {
            _items.Remove(entity.Handle);
            _snapshot = null;
        }
    }

    internal abstract class EntityView : IGameEntity
    {
        protected WorldView World { get; }
        public EntityHandle Handle { get; }
        public Guid? PersistentId { get; private set; }
        public SessionRole Role => World.Role;
        public bool IsValid { get; private set; } = true;

        protected EntityView(WorldView world, EntityHandle handle, Guid? persistentId) =>
            (World, Handle, PersistentId) = (world, handle, persistentId);

        internal void SetPersistentId(Guid id) => PersistentId = id;
        internal void Invalidate()
        {
            IsValid = false;
            Release();
        }
        protected abstract void Release();

        protected void CheckLive()
        {
            World.CheckThread();
            if (!IsValid)
            {
                throw new InvalidOperationException($"Entity {Handle} has left its world session.");
            }
        }
    }

    internal readonly record struct ShipReading(Vector3 Position, float Mass, int PartCount);
    internal readonly record struct PlayerReading(string Name, Vector3 Position);

    internal sealed class ShipView : EntityView, IShip
    {
        private readonly EntityIndex<IPart> _parts = new();
        private Func<ShipReading>? _read;
        internal ShipView(WorldView world, EntityHandle handle, Guid? persistentId, Func<ShipReading> read)
            : base(world, handle, persistentId) => _read = read;

        public Vector3 Position => Read().Position;
        public float Mass => Read().Mass;
        public int PartCount => Read().PartCount;
        public IReadOnlyList<IPart> Parts
        {
            get
            {
                CheckLive();
                return _parts.Snapshot;
            }
        }

        internal void Add(PartView part) => _parts.Add(part);
        internal void Remove(PartView part) => _parts.Remove(part);
        protected override void Release() => _read = null;
        private ShipReading Read()
        {
            CheckLive();
            return _read!();
        }
    }

    internal sealed class PartView : EntityView, IPart
    {
        private Func<Vector3>? _read;
        private PartContext? _custom;

        internal PartView(WorldView world, EntityHandle handle, ShipView ship, ContentId definition, bool isCustom, Func<Vector3> read)
            : base(world, handle, null) =>
            (Parent, DefinitionId, IsCustom, _read) = (ship, definition, isCustom, read);

        internal ShipView Parent { get; private set; }
        public IShip Ship => Parent;
        public ContentId DefinitionId { get; }
        public bool IsCustom { get; }
        public PartContext? Custom
        {
            get
            {
                World.CheckThread();
                return _custom is { IsActive: true } ? _custom : null;
            }
        }
        public Vector3 LocalPosition
        {
            get
            {
                CheckLive();
                return _read!();
            }
        }
        public PartResources Resources { get; internal set; } = PartResources.Empty;

        internal void Move(ShipView ship)
        {
            if (ReferenceEquals(Parent, ship))
            {
                return;
            }
            Parent.Remove(this);
            Parent = ship;
            ship.Add(this);
        }

        internal void Attach(PartContext? context) => _custom = context;
        protected override void Release()
        {
            _read = null;
            _custom = null;
        }
    }

    internal sealed class PlayerView : EntityView, IPlayer
    {
        public IInventory? Inventory { get; internal set; }
        private Func<PlayerReading>? _read;
        internal PlayerView(WorldView world, EntityHandle handle, Guid? persistentId, Func<PlayerReading> read)
            : base(world, handle, persistentId) => _read = read;
        public string Name => Read().Name;
        public Vector3 Position => Read().Position;
        protected override void Release() => _read = null;
        private PlayerReading Read()
        {
            CheckLive();
            return _read!();
        }
    }
}
