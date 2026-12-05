using StellarWorks.API;

namespace StellarWorks.Persistence
{
    public enum EntityKind { Ship = 1, Part = 2, Player = 3, Custom = 4 }

    public sealed record PersistentEntity(Guid Id, EntityKind Kind, Guid? ParentId, ContentId? Content);

    internal sealed record EntityRow(PersistentEntity Entity, string? NativeKey);
    internal sealed record ComponentRow(Guid EntityId, ContentId Type, int Version, string Payload);

    internal sealed class EntityRegistry
    {
        private readonly Dictionary<Guid, EntityRow> _rows = new();
        private readonly Dictionary<(EntityKind, string), Guid> _native = new();

        internal EntityRegistry(IEnumerable<EntityRow> rows)
        {
            foreach (var row in rows)
            {
                Add(row);
            }
        }

        internal IEnumerable<EntityRow> Rows => _rows.Values;
        internal EntityRow Get(Guid id) => _rows.TryGetValue(id, out var row) ? row :
            throw new KeyNotFoundException($"Unknown persistent entity '{id:N}'.");
        internal bool TryGet(EntityKind kind, string nativeKey, out EntityRow row)
        {
            if (_native.TryGetValue((kind, nativeKey), out var id))
            {
                row = _rows[id];
                return true;
            }

            row = null!;
            return false;
        }

        internal EntityRow Create(EntityKind kind, string? nativeKey, Guid? parent = null,
            ContentId? content = null)
        {
            Guid id;
            do { id = Guid.NewGuid(); } while (_rows.ContainsKey(id));
            var row = new EntityRow(new PersistentEntity(id, kind, parent, content), nativeKey);
            Add(row);
            return row;
        }

        internal void Update(EntityRow row)
        {
            var old = Get(row.Entity.Id);
            if (old.Entity.Kind != row.Entity.Kind)
            {
                throw new InvalidOperationException("The kind of a persistent entity cannot change.");
            }
            if (old.NativeKey != row.NativeKey)
            {
                if (row.NativeKey != null)
                {
                    _native.Add((row.Entity.Kind, row.NativeKey), row.Entity.Id);
                }
                if (old.NativeKey != null)
                {
                    _native.Remove((old.Entity.Kind, old.NativeKey));
                }
            }

            _rows[row.Entity.Id] = row;
        }

        internal void Remove(Guid id)
        {
            if (_rows.Remove(id, out var row) && row.NativeKey != null)
            {
                _native.Remove((row.Entity.Kind, row.NativeKey));
            }
        }

        private void Add(EntityRow row)
        {
            var id = row.Entity.Id;
            if (id == Guid.Empty || _rows.ContainsKey(id))
            {
                throw new InvalidDataException($"Invalid or duplicate persistent entity '{id:N}'.");
            }
            if (row.NativeKey != null && !_native.TryAdd((row.Entity.Kind, row.NativeKey), id))
            {
                throw new InvalidDataException($"Duplicate native binding '{row.NativeKey}'.");
            }
            _rows.Add(id, row);
        }
    }
}
