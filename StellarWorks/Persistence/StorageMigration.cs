
namespace StellarWorks.Persistence
{
    internal sealed class StorageSchema
    {
        internal int Version { get; set; } = 1;
        internal Dictionary<int, Action<StorageMigration>> Steps { get; } = new();
    }

    /// <summary>Provides temporary access to a mod's stored values while upgrading one database.</summary>
    /// <remarks>Use the migration and its data views on the calling thread within the synchronous upgrade callback.</remarks>
    public sealed class StorageMigration : IDisposable
    {
        private readonly StorageSnapshot _snapshot;
        private readonly string _mod;
        private readonly List<StorageSession.Edit> _edits = new();
        private readonly bool _global;
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private bool _closed;

        internal StorageMigration(StorageSnapshot snapshot, string mod, bool global) =>
            (_snapshot, _mod, _global) = (snapshot, mod, global);

        /// <summary>Gets whether the migration is running for the database shared across worlds.</summary>
        public bool IsGlobal => _global;

        /// <summary>Gets the scopes and entity IDs that currently contain entries for this mod.</summary>
        public IReadOnlyList<(StorageScope Scope, Guid Entity)> Scopes
        {
            get
            {
                CheckOpen();
                return _snapshot.Values.Keys.Where(key => key.Mod == _mod)
                    .Select(key => (key.Scope.Kind, key.Scope.Entity)).Distinct().ToArray();
            }
        }

        /// <summary>Opens a data view for a scope in the current database.</summary>
        /// <param name="scope">The scope to edit.</param>
        /// <param name="entity">The persistent ID for an entity scope. Use <see cref="Guid.Empty"/> for a global or world scope.</param>
        /// <returns>A data view valid for the duration of the migration callback.</returns>
        /// <exception cref="ArgumentException">The scope is invalid or the entity ID is inappropriate for the selected scope.</exception>
        /// <exception cref="InvalidOperationException">The scope belongs to a different database or the migration is unavailable on this thread.</exception>
        public IModData For(StorageScope scope, Guid entity = default)
        {
            CheckOpen();
            if (!Enum.IsDefined(typeof(StorageScope), scope) ||
                (scope is StorageScope.Global or StorageScope.World) != (entity == Guid.Empty))
            {
                throw new ArgumentException("Supply a persistent ID for an entity scope.");
            }
            if (_global != (scope == StorageScope.Global))
            {
                throw new InvalidOperationException("This scope belongs to a different database.");
            }
            var edit = new StorageSession.Edit(_snapshot, _mod, new ScopeKey(scope, entity));
            _edits.Add(edit);
            return edit;
        }

        private void CheckOpen()
        {
            if (_closed || _thread != Environment.CurrentManagedThreadId)
            {
                throw new InvalidOperationException("The migration is only valid inside its synchronous callback.");
            }
        }

        /// <summary>Closes the migration and invalidates its open data views.</summary>
        public void Dispose()
        {
            foreach (var edit in _edits)
            {
                edit.Dispose();
            }
            _closed = true;
        }
    }
}
