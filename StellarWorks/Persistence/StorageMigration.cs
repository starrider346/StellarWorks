
namespace StellarWorks.Persistence
{
    internal sealed class StorageSchema
    {
        internal int Version { get; set; } = 1;
        internal Dictionary<int, Action<StorageMigration>> Steps { get; } = new();
    }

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

        public bool IsGlobal => _global;

        public IReadOnlyList<(StorageScope Scope, Guid Entity)> Scopes
        {
            get
            {
                CheckOpen();
                return _snapshot.Values.Keys.Where(key => key.Mod == _mod)
                    .Select(key => (key.Scope.Kind, key.Scope.Entity)).Distinct().ToArray();
            }
        }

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
