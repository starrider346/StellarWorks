using StellarWorks.Core;

namespace StellarWorks.Persistence
{
    /// <summary>Selects the lifetime or persistent entity to which stored values belong.</summary>
    public enum StorageScope
    {
        /// <summary>Local data shared across worlds.</summary>
        Global,

        /// <summary>Data stored with one authoritative world.</summary>
        World,

        /// <summary>Data associated with a persistent ship.</summary>
        Ship,

        /// <summary>Data associated with a persistent part.</summary>
        Part,

        /// <summary>Data associated with a persistent player.</summary>
        Player,

        /// <summary>Data associated with a mod-defined persistent entity.</summary>
        Entity
    }

    /// <summary>Reads and writes JSON values within one mod storage scope.</summary>
    /// <remarks>Keys are case-sensitive and accept 1–256 characters without control characters.</remarks>
    public interface IModData
    {
        /// <summary>Reads a value by key and deserializes it as the requested type.</summary>
        /// <typeparam name="T">The type to deserialize the value as.</typeparam>
        /// <param name="key">The key within the scope.</param>
        /// <param name="defaultValue">The fallback when the key is absent.</param>
        /// <returns>The stored value, or <paramref name="defaultValue"/> for a missing key.</returns>
        T Get<T>(string key, T defaultValue = default!);
        /// <summary>Tests whether the scope contains a stored entry.</summary>
        /// <param name="key">The key to check.</param>
        /// <returns><see langword="true"/> when the key exists, including entries whose value is JSON null.</returns>
        bool Contains(string key);
        /// <summary>Stores or replaces a value in this scope.</summary>
        /// <typeparam name="T">The type of the value to serialize.</typeparam>
        /// <param name="key">The key within the scope.</param>
        /// <param name="value">The value to serialize to JSON.</param>
        void Set<T>(string key, T value);
        /// <summary>Removes a value from the scope.</summary>
        /// <param name="key">The key to remove.</param>
        /// <returns><see langword="true"/> if an entry was removed.</returns>
        bool Remove(string key);
        /// <summary>Lists the keys present in this scope.</summary>
        /// <returns>A snapshot sorted in ordinal order.</returns>
        IReadOnlyList<string> Keys();
    }

    /// <summary>Provides direct access and atomic batch edits for one mod storage scope.</summary>
    public interface IModStorage : IModData
    {
        /// <summary>Applies edits to a copy of the scope and commits them together if the callback succeeds.</summary>
        /// <param name="operation">A synchronous callback that reads and writes through the supplied <see cref="IModData"/>.</param>
        /// <remarks>The supplied data view is valid only during the callback. Use it for all writes in the batch.</remarks>
        /// <exception cref="ArgumentNullException"><paramref name="operation"/> is <see langword="null"/>.</exception>
        void Batch(Action<IModData> operation);
    }

    internal readonly record struct ScopeKey(StorageScope Kind, Guid Entity)
    {
        internal static ScopeKey Global => new(StorageScope.Global, Guid.Empty);
        internal static ScopeKey World => new(StorageScope.World, Guid.Empty);

        internal static ScopeKey For(StorageScope kind, Guid entity)
        {
            if (entity == Guid.Empty)
            {
                throw new ArgumentException("A scoped entity needs a persistent ID.", nameof(entity));
            }
            return new ScopeKey(kind, entity);
        }
    }

    internal readonly record struct StorageKey(string Mod, ScopeKey Scope, string Key);
    internal sealed record StorageSnapshot(Dictionary<string, int> Versions, Dictionary<StorageKey, string> Values)
    {
        internal static StorageSnapshot Empty() => new(new Dictionary<string, int>(StringComparer.Ordinal), new());
        internal StorageSnapshot Copy() => new(new Dictionary<string, int>(Versions, StringComparer.Ordinal), new(Values));
    }

    internal sealed class StorageSession : IDisposable
    {
        private readonly object _gate = new();
        private readonly Action<StorageSnapshot>? _writeThrough;
        private StorageSnapshot _data;
        private bool _inBatch;
        private bool _disposed;

        internal StorageSession(StorageSnapshot data, Action<StorageSnapshot>? writeThrough = null) =>
            (_data, _writeThrough) = (data.Copy(), writeThrough);

        internal StorageSnapshot Capture()
        {
            lock (_gate)
            {
                CheckRead();
                return _data.Copy();
            }
        }

        internal IModStorage For(string mod, ScopeKey scope, Action? validate = null) => new Scope(this, mod, scope, validate);

        internal void Activate(string owner, StorageSchema schema)
        {
            lock (_gate)
            {
                CheckWrite();
                var exists = _data.Versions.TryGetValue(owner, out var version);
                if (exists && version == schema.Version)
                {
                    return;
                }
                if (version > schema.Version)
                {
                    throw new InvalidDataException($"Mod '{owner}' uses storage schema {schema.Version}; saved data uses {version}.");
                }

                var next = _data.Copy();
                _inBatch = true;
                try
                {
                    if (exists)
                    {
                        while (version < schema.Version)
                        {
                            if (!schema.Steps.TryGetValue(version, out var step))
                            {
                                throw new InvalidDataException($"Mod '{owner}' has no storage migration from version {version}.");
                            }
                            using var migration = new StorageMigration(next, owner, _writeThrough != null);
                            try
                            {
                                step(migration);
                            }
                            catch (Exception error)
                            {
                                throw new InvalidDataException($"Mod '{owner}' storage migration from version {version} failed.", error);
                            }
                            version++;
                        }
                    }

                    next.Versions[owner] = schema.Version;
                    _writeThrough?.Invoke(next);
                    _data = next;
                }
                finally
                {
                    _inBatch = false;
                }
            }
        }

        internal void RemoveEntity(Guid entity)
        {
            lock (_gate)
            {
                CheckWrite();
                foreach (var key in _data.Values.Keys.Where(key => key.Scope.Entity == entity).ToArray())
                {
                    _data.Values.Remove(key);
                }
            }
        }

        private void CheckRead()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(StorageSession), "This storage session has closed.");
            }
        }

        private void CheckWrite()
        {
            CheckRead();
            if (_inBatch)
            {
                throw new InvalidOperationException("Use the active storage batch during a storage callback.");
            }
        }

        internal static string ValidateKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 256 || key.Any(char.IsControl))
            {
                throw new ArgumentException("Storage keys need 1–256 printable characters.", nameof(key));
            }
            return key;
        }

        private sealed class Scope : IModStorage
        {
            private readonly StorageSession _session;
            private readonly string _mod;
            private readonly ScopeKey _scope;
            private readonly Action? _validate;

            internal Scope(StorageSession session, string mod, ScopeKey scope, Action? validate) =>
                (_session, _mod, _scope, _validate) = (session, mod, scope, validate);

            private StorageKey Key(string key) => new(_mod, _scope, ValidateKey(key));

            public T Get<T>(string key, T defaultValue)
            {
                string? json;
                lock (_session._gate)
                {
                    _session.CheckRead();
                    _validate?.Invoke();
                    _session._data.Values.TryGetValue(Key(key), out json);
                }

                return json == null ? defaultValue : JsonData.Decode<T>(json);
            }

            public bool Contains(string key)
            {
                lock (_session._gate)
                {
                    _session.CheckRead();
                    _validate?.Invoke();
                    return _session._data.Values.ContainsKey(Key(key));
                }
            }

            public IReadOnlyList<string> Keys()
            {
                lock (_session._gate)
                {
                    _session.CheckRead();
                    _validate?.Invoke();
                    return ListKeys(_session._data, _mod, _scope);
                }
            }

            public void Set<T>(string key, T value)
            {
                lock (_session._gate)
                {
                    _session.CheckWrite();
                    _validate?.Invoke();
                    var next = _session._writeThrough == null ? _session._data : _session._data.Copy();
                    next.Values[Key(key)] = JsonData.Encode(value);
                    _session._writeThrough?.Invoke(next);
                    _session._data = next;
                }
            }

            public bool Remove(string key)
            {
                lock (_session._gate)
                {
                    _session.CheckWrite();
                    _validate?.Invoke();
                    var next = _session._writeThrough == null ? _session._data : _session._data.Copy();
                    if (!next.Values.Remove(Key(key)))
                    {
                        return false;
                    }
                    _session._writeThrough?.Invoke(next);
                    _session._data = next;
                    return true;
                }
            }

            public void Batch(Action<IModData> operation)
            {
                if (operation == null)
                {
                    throw new ArgumentNullException(nameof(operation));
                }
                lock (_session._gate)
                {
                    _session.CheckWrite();
                    _validate?.Invoke();
                    var next = _session._data.Copy();
                    using var batch = new Edit(next, _mod, _scope);
                    _session._inBatch = true;
                    try
                    {
                        operation(batch);
                        _session._writeThrough?.Invoke(next);
                        _session._data = next;
                    }
                    finally
                    {
                        _session._inBatch = false;
                    }
                }
            }
        }

        private static string[] ListKeys(StorageSnapshot data, string mod, ScopeKey scope) =>
            data.Values.Keys.Where(key => key.Mod == mod && key.Scope == scope)
                .Select(key => key.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();

        internal sealed class Edit : IModData, IDisposable
        {
            private StorageSnapshot? _data;
            private readonly string _mod;
            private readonly ScopeKey _scope;
            private readonly int _thread = Environment.CurrentManagedThreadId;

            internal Edit(StorageSnapshot data, string mod, ScopeKey scope) => (_data, _mod, _scope) = (data, mod, scope);

            private StorageSnapshot Data => _data != null && _thread == Environment.CurrentManagedThreadId ? _data :
                throw new InvalidOperationException("The storage edit is only valid inside its synchronous callback.");
            private StorageKey Key(string key) => new(_mod, _scope, ValidateKey(key));

            public T Get<T>(string key, T defaultValue) =>
                Data.Values.TryGetValue(Key(key), out var json) ? JsonData.Decode<T>(json) : defaultValue;
            public bool Contains(string key) => Data.Values.ContainsKey(Key(key));
            public void Set<T>(string key, T value) => Data.Values[Key(key)] = JsonData.Encode(value);
            public bool Remove(string key) => Data.Values.Remove(Key(key));
            public IReadOnlyList<string> Keys() => ListKeys(Data, _mod, _scope);
            public void Dispose() => _data = null;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                CheckWrite();
                _disposed = true;
            }
        }
    }
}
