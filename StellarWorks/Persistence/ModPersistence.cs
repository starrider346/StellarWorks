using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Persistence
{
    public sealed class ModPersistence
    {
        private readonly Framework _framework;
        private readonly string _owner;
        internal StorageSchema Schema { get; } = new();

        internal ModPersistence(Framework framework, string owner) => (_framework, _owner) = (framework, owner);

        public Guid? WorldId => _framework.World?.Id;
        public bool IsWorldAuthority => _framework.World?.Authority == true;

        public IModStorage Global
        {
            get
            {
                _framework.CheckThread();
                var storage = _framework.Global;
                storage.Activate(_owner, Schema);
                return storage.For(_owner, ScopeKey.Global);
            }
        }

        public IModStorage World => AuthoritativeWorld.Storage.For(_owner, ScopeKey.World);

        public IModStorage ForShip(Guid id) => For(EntityKind.Ship, StorageScope.Ship, id);
        public IModStorage ForPart(Guid id) => For(EntityKind.Part, StorageScope.Part, id);
        public IModStorage ForPlayer(Guid id) => For(EntityKind.Player, StorageScope.Player, id);
        public IModStorage ForEntity(Guid id) => For(EntityKind.Custom, StorageScope.Entity, id);
        public IModStorage ForPart(PartContext part) => ForPart(part.Id);

        public IReadOnlyList<PersistentEntity> Entities(EntityKind kind) => AuthoritativeWorld.Entities.Rows
            .Where(row => row.Entity.Kind == kind)
            .Select(row => row.Entity)
            .Where(entity => entity.Kind != EntityKind.Custom || entity.Content?.Owner == _owner).ToArray();

        public PersistentEntity CreateEntity(string kind)
        {
            var world = AuthoritativeWorld;
            if (world.View.Saving || world.View.InPolicy || world.View.State == WorldState.Unloading)
            {
                throw new InvalidOperationException("Persistent entity creation is unavailable during save, policy dispatch or world teardown.");
            }
            return world.Entities.Create(EntityKind.Custom, null, content: new ContentId(_owner, kind)).Entity;
        }

        public void DefineSchema(int version)
        {
            CheckRegistration();
            if (version < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(version));
            }
            Schema.Version = version;
        }

        public void RegisterMigration(int fromVersion, Action<StorageMigration> operation)
        {
            CheckRegistration();
            if (fromVersion < 1 || operation == null || !Schema.Steps.TryAdd(fromVersion, operation))
            {
                throw new ArgumentException($"Invalid or duplicate migration from version {fromVersion}.");
            }
        }

        private IModStorage For(EntityKind kind, StorageScope scope, Guid id)
        {
            var world = AuthoritativeWorld;
            void Validate()
            {
                _framework.CheckThread();
                var entity = world.Entities.Get(id).Entity;
                if (entity.Kind != kind || (kind == EntityKind.Custom && entity.Content?.Owner != _owner))
                {
                    throw new InvalidOperationException($"Entity '{id:N}' is outside the requested scope.");
                }
            }

            Validate();
            return world.Storage.For(_owner, ScopeKey.For(scope, id), Validate);
        }

        private WorldSession AuthoritativeWorld
        {
            get
            {
                _framework.CheckThread();
                if (_framework.World is { Authority: true } world)
                {
                    return world;
                }
                throw new InvalidOperationException("World storage requires an active authoritative world.");
            }
        }

        private void CheckRegistration()
        {
            _framework.CheckThread();
            if (_framework.Frozen)
            {
                throw new InvalidOperationException("Storage migration registration has closed.");
            }
        }
    }

    internal sealed class WorldSession : IDisposable
    {
        internal WorldSession(OpenedWorld world, bool authority, Action<string> log, Action checkThread)
        {
            Id = world.Id;
            Authority = authority;
            Storage = new StorageSession(world.Snapshot.Storage);
            Entities = new EntityRegistry(world.Snapshot.Entities);
            Loaded = world.Snapshot;
            View = new WorldView(world.Id, authority, checkThread);
            Runtime = new PartRuntime(log) { AssertResourceControl = AssertResourceControl, Session = View };
        }

        internal Guid Id { get; }
        internal bool Authority { get; }
        internal StorageSession Storage { get; }
        internal EntityRegistry Entities { get; }
        internal WorldSnapshot Loaded { get; }
        internal PartRuntime Runtime { get; }
        internal WorldView View { get; }

        private void AssertResourceControl()
        {
            View.CheckThread();
            if (View.Saving || View.InPolicy || View.State is WorldState.Unloading or WorldState.Unloaded)
            {
                throw new InvalidOperationException("Resource controls are unavailable while saving, unloading or evaluating a gameplay policy.");
            }
        }

        public void Dispose()
        {
            try
            {
                Runtime.Dispose();
            }
            finally
            {
                View.Close();
                Storage.Dispose();
            }
        }
    }
}
