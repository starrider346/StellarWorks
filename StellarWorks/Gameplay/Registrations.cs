using StellarWorks.API;

namespace StellarWorks.Gameplay
{
    internal sealed class RegistrationScope
    {
        private readonly HashSet<IDisposable> _entries = new();
        private bool _closed;

        internal void Add(IDisposable entry)
        {
            if (_closed)
            {
                throw new InvalidOperationException("The registration lifetime has ended.");
            }
            _entries.Add(entry);
        }

        internal void Remove(IDisposable entry) => _entries.Remove(entry);

        internal void Close()
        {
            _closed = true;
            foreach (var entry in _entries.ToArray())
            {
                entry.Dispose();
            }
        }
    }

    internal sealed class OrderedRegistrations<T>
    {
        private readonly Dictionary<ContentId, Entry> _entries = new();
        private readonly Comparison<Entry> _compare;
        private readonly Action _checkThread;
        private Entry[]? _ordered;

        internal OrderedRegistrations(Action checkThread, Comparison<Entry>? compare = null)
        {
            _checkThread = checkThread;
            _compare = compare ?? ComparePriority;
        }

        internal bool Any => _entries.Count != 0;

        internal Entry[] Ordered
        {
            get
            {
                if (_ordered != null)
                {
                    return _ordered;
                }
                _ordered = _entries.Values.ToArray();
                Array.Sort(_ordered, _compare);
                return _ordered;
            }
        }

        internal IDisposable Add(ContentId id, int priority, T value, RegistrationScope scope)
        {
            _checkThread();
            if (_entries.ContainsKey(id))
            {
                throw new InvalidOperationException($"Registration '{id}' already exists on this endpoint.");
            }
            var entry = new Entry(this, scope, id, priority, value);
            scope.Add(entry);
            _entries.Add(id, entry);
            _ordered = null;
            return entry;
        }

        internal static int ComparePriority(Entry left, Entry right)
        {
            var priority = right.Priority.CompareTo(left.Priority);
            return priority != 0 ? priority : left.Id.CompareTo(right.Id);
        }

        internal sealed class Entry : IDisposable
        {
            private OrderedRegistrations<T>? _registry;
            private RegistrationScope? _scope;

            internal Entry(OrderedRegistrations<T> registry, RegistrationScope scope, ContentId id, int priority, T value) =>
                (_registry, _scope, Id, Priority, Value) = (registry, scope, id, priority, value);

            internal ContentId Id { get; }
            internal int Priority { get; }
            internal T Value { get; private set; }
            internal bool Active => _registry != null;

            public void Dispose()
            {
                if (_registry is not { } registry)
                {
                    return;
                }
                registry._checkThread();
                registry._entries.Remove(Id);
                registry._ordered = null;
                _scope!.Remove(this);
                _registry = null;
                _scope = null;
                Value = default!;
            }
        }
    }
}
