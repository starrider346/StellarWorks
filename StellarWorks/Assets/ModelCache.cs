namespace StellarWorks.Assets
{
    public sealed class ModelLease : IDisposable
    {
        private Action? _release;

        internal ModelLease(ModelAsset asset, Action release) => (Asset, _release) = (asset, release);
        public ModelAsset Asset { get; }

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    public sealed class ModAssets
    {
        private readonly ModelCache _cache;
        private readonly string _owner;
        private readonly int _gameThread = Environment.CurrentManagedThreadId;

        internal ModAssets(ModelCache cache, string owner) => (_cache, _owner) = (cache, owner);

        public Task<ModelLease> LoadModelAsync(string path, CancellationToken cancellationToken = default) =>
            _cache.AcquireAsync(AssetReference.Parse(_owner, path), cancellationToken);

        public UnityModelInstance InstantiateModel(ModelLease model, UnityEngine.Transform parent)
        {
            if (Environment.CurrentManagedThreadId != _gameThread)
            {
                throw new InvalidOperationException("Unity models must be instantiated on the game thread.");
            }
            return new UnityModelInstance(model.Asset, parent);
        }

        public void InvalidateModel(string path) => _cache.Invalidate(new AssetReference(_owner, path));
    }

    internal sealed class ModelCache : IDisposable
    {
        private readonly object _gate = new();
        private readonly AssetPaths _paths;
        private readonly Dictionary<AssetReference, Entry> _entries = new();
        private bool _disposed;

        internal ModelCache(AssetPaths paths) => _paths = paths;

        internal async Task<ModelLease> AcquireAsync(AssetReference asset, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entry entry;
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(ModelCache));
                }
                if (!_entries.TryGetValue(asset, out entry!))
                {
                    if (!ModelAsset.Supports(asset.Path))
                    {
                        throw new InvalidDataException($"No importer for model '{asset}'.");
                    }
                    entry = new Entry(ModelAsset.ImportAsync(asset, _paths));
                    _entries.Add(asset, entry);
                    _ = ObserveFailure(asset, entry);
                }

                entry.References++;
            }

            try
            {
                var model = await Await(entry.Import, cancellationToken).ConfigureAwait(false);
                return new ModelLease(model, () => Release(entry));
            }
            catch
            {
                Release(entry);
                if (entry.Import.IsFaulted || entry.Import.IsCanceled)
                {
                    Evict(asset, entry);
                }
                throw;
            }
        }

        internal void Invalidate(AssetReference asset)
        {
            lock (_gate)
            {
                _entries.Remove(asset);
            }
        }

        internal void Trim()
        {
            lock (_gate)
            {
                foreach (var asset in _entries.Where(pair => pair.Value.References == 0 && pair.Value.Import.IsCompleted)
                             .Select(pair => pair.Key).ToArray())
                {
                    _entries.Remove(asset);
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _entries.Clear();
            }
        }

        private async Task ObserveFailure(AssetReference asset, Entry entry)
        {
            try
            {
                await entry.Import.ConfigureAwait(false);
            }
            catch
            {
                Evict(asset, entry);
            }
        }

        private void Evict(AssetReference asset, Entry entry)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(asset, out var current) && ReferenceEquals(current, entry))
                {
                    _entries.Remove(asset);
                }
            }
        }

        private void Release(Entry entry)
        {
            lock (_gate)
            {
                entry.References--;
            }
        }

        private static async Task<ModelAsset> Await(Task<ModelAsset> task, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled || task.IsCompleted)
            {
                return await task.ConfigureAwait(false);
            }

            var interrupted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => interrupted.TrySetResult(true));
            if (await Task.WhenAny(task, interrupted.Task).ConfigureAwait(false) != task)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            return await task.ConfigureAwait(false);
        }

        private sealed class Entry
        {
            internal Entry(Task<ModelAsset> import) => Import = import;
            internal Task<ModelAsset> Import { get; }
            internal int References { get; set; }
        }
    }
}
