using System.Numerics;
using StellarWorks.API;
using StellarWorks.Industry;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Gameplay
{
    public enum SessionRole { Authority, Client }
    public enum WorldState { Opening, Loaded, Unloading, Unloaded }

    public readonly record struct EntityHandle(Guid SessionId, long Serial);

    public interface IWorld
    {
        Guid Id { get; }
        Guid SessionId { get; }
        SessionRole Role { get; }
        WorldState State { get; }
        IReadOnlyList<IShip> Ships { get; }
        IReadOnlyList<IPlayer> Players { get; }
        WorldResources Resources { get; }
        bool? IsResearched(ContentId technology);
        IShip? FindShip(EntityHandle handle);
        IPart? FindPart(EntityHandle handle);
        IPlayer? FindPlayer(EntityHandle handle);
    }

    public interface IGameEntity
    {
        EntityHandle Handle { get; }
        Guid? PersistentId { get; }
        SessionRole Role { get; }
        bool IsValid { get; }
    }

    public interface IShip : IGameEntity
    {
        Vector3 Position { get; }
        float Mass { get; }
        int PartCount { get; }
        IReadOnlyList<IPart> Parts { get; }
    }

    public interface IPart : IGameEntity
    {
        IShip Ship { get; }
        ContentId DefinitionId { get; }
        bool IsCustom { get; }
        Vector3 LocalPosition { get; }
        PartResources Resources { get; }
        PartContext? Custom { get; }
    }

    public interface IPlayer : IGameEntity
    {
        IInventory? Inventory { get; }
        string Name { get; }
        Vector3 Position { get; }
    }

    public sealed class ModWorld
    {
        private readonly Core.Framework _framework;
        internal ModWorld(Core.Framework framework) => _framework = framework;

        public IWorld? Current
        {
            get
            {
                _framework.CheckThread();
                return _framework.World?.View;
            }
        }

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
