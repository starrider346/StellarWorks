using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Persistence
{
    /// <summary>Provides mod-scoped storage and persistent world entity identities.</summary>
    /// <remarks>Open storage scopes on the game thread. World and entity scopes require the local authority. World data is saved with the native world.</remarks>
    public sealed class ModPersistence
    {
        private readonly Framework _framework;
        private readonly string _owner;
        internal StorageSchema Schema { get; } = new();

        internal ModPersistence(Framework framework, string owner) => (_framework, _owner) = (framework, owner);

        /// <summary>Gets the persistent ID of the current world, or <see langword="null"/> outside a session.</summary>
        public Guid? WorldId => _framework.World?.Id;
        /// <summary>Gets whether the local peer is authoritative for the current world.</summary>
        public bool IsWorldAuthority => _framework.World?.Authority == true;

        /// <summary>Gets this mod's local storage shared across worlds. Changes are written through to the database.</summary>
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

        /// <summary>Gets this mod's storage for the current authoritative world.</summary>
        /// <exception cref="InvalidOperationException">No authoritative world is open or the call is on a different thread.</exception>
        public IModStorage World => AuthoritativeWorld.Storage.For(_owner, ScopeKey.World);

        /// <summary>Opens this mod's storage for a persistent ship.</summary>
        /// <param name="id">The ship's persistent ID in the current world.</param>
        /// <returns>The mod's ship-scoped storage.</returns>
        /// <exception cref="KeyNotFoundException">The ID is unknown in this world.</exception>
        /// <exception cref="InvalidOperationException">The world is unavailable, the ID belongs to another entity kind, or the call is on a different thread.</exception>
        public IModStorage ForShip(Guid id) => For(EntityKind.Ship, StorageScope.Ship, id);
        /// <summary>Opens this mod's storage for a persistent part.</summary>
        /// <param name="id">The part's persistent ID in the current world.</param>
        /// <returns>The mod's part-scoped storage.</returns>
        /// <exception cref="KeyNotFoundException">The ID is unknown in this world.</exception>
        /// <exception cref="InvalidOperationException">The world is unavailable, the ID belongs to another entity kind, or the call is on a different thread.</exception>
        public IModStorage ForPart(Guid id) => For(EntityKind.Part, StorageScope.Part, id);
        /// <summary>Opens this mod's storage for a persistent player.</summary>
        /// <param name="id">The player's persistent ID in the current world.</param>
        /// <returns>The mod's player-scoped storage.</returns>
        /// <exception cref="KeyNotFoundException">The ID is unknown in this world.</exception>
        /// <exception cref="InvalidOperationException">The world is unavailable, the ID belongs to another entity kind, or the call is on a different thread.</exception>
        public IModStorage ForPlayer(Guid id) => For(EntityKind.Player, StorageScope.Player, id);
        /// <summary>Opens storage for a custom entity owned by this mod.</summary>
        /// <param name="id">The custom entity's persistent ID in the current world.</param>
        /// <returns>The mod's custom entity storage.</returns>
        /// <exception cref="KeyNotFoundException">The ID is unknown in this world.</exception>
        /// <exception cref="InvalidOperationException">The world is unavailable, the entity is outside this mod's custom scope, or the call is on a different thread.</exception>
        public IModStorage ForEntity(Guid id) => For(EntityKind.Custom, StorageScope.Entity, id);
        /// <summary>Opens this mod's storage for the persistent ID of a part context.</summary>
        /// <param name="part">The part context that provides the persistent ID.</param>
        /// <returns>The storage scope described by <see cref="ForPart(Guid)"/>.</returns>
        public IModStorage ForPart(PartContext part) => ForPart(part.Id);

        /// <summary>Lists persistent entities of a given kind in the current authoritative world.</summary>
        /// <param name="kind">The kind of entity to include.</param>
        /// <returns>A snapshot of matching entities. For <see cref="EntityKind.Custom"/>, it includes only entities owned by this mod.</returns>
        public IReadOnlyList<PersistentEntity> Entities(EntityKind kind) => AuthoritativeWorld.Entities.Rows
            .Where(row => row.Entity.Kind == kind)
            .Select(row => row.Entity)
            .Where(entity => entity.Kind != EntityKind.Custom || entity.Content?.Owner == _owner).ToArray();

        /// <summary>Creates a new persistent custom entity in the authoritative world.</summary>
        /// <param name="kind">The local kind ID to record under this mod's namespace.</param>
        /// <returns>The saved entity identity, which can be used with <see cref="ForEntity"/>.</returns>
        /// <exception cref="ArgumentException"><paramref name="kind"/> is invalid.</exception>
        /// <exception cref="InvalidOperationException">The call is off the game thread, the authoritative world is unavailable, or creation is blocked during save, policy dispatch or teardown.</exception>
        public PersistentEntity CreateEntity(string kind)
        {
            var world = AuthoritativeWorld;
            if (world.View.Saving || world.View.InPolicy || world.View.State == WorldState.Unloading)
            {
                throw new InvalidOperationException("Persistent entity creation is unavailable during save, policy dispatch or world teardown.");
            }
            return world.Entities.Create(EntityKind.Custom, null, content: new ContentId(_owner, kind)).Entity;
        }

        /// <summary>Declares the current schema version for this mod's stored data.</summary>
        /// <param name="version">The positive schema version. The default is 1.</param>
        /// <remarks>Set the schema during initialization before accessing storage so any migrations run against the intended version.</remarks>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than 1.</exception>
        public void DefineSchema(int version)
        {
            CheckRegistration();
            if (version < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(version));
            }
            Schema.Version = version;
        }

        /// <summary>Registers a callback to upgrade stored data by one schema version.</summary>
        /// <param name="fromVersion">The positive version to upgrade from.</param>
        /// <param name="operation">The synchronous upgrade applied when a database opens with that version.</param>
        /// <remarks>Register migrations during initialization. The callback may run for the global database and for each loaded world database.</remarks>
        /// <exception cref="ArgumentException">The version or callback is invalid, or a migration is already registered for that version.</exception>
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
