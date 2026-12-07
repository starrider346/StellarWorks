namespace StellarWorks.Assets
{
    /// <summary>Holds a reference to a cached model until released.</summary>
    public sealed class ModelLease : IDisposable
    {
        private Action? _release;

        internal ModelLease(ModelAsset asset, Action release) => (Asset, _release) = (asset, release);
        /// <summary>Gets the imported model held by this lease.</summary>
        public ModelAsset Asset { get; }

        /// <summary>Releases the cache reference. Subsequent calls have no effect.</summary>
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    /// <summary>Loads mod-owned models and creates Unity instances from them.</summary>
    public sealed class ModAssets
    {
        private readonly ModelCache _cache;
        private readonly string _owner;
        private readonly int _gameThread = Environment.CurrentManagedThreadId;

        internal ModAssets(ModelCache cache, string owner) => (_cache, _owner) = (cache, owner);

        /// <summary>Loads or reuses a cached static glTF model.</summary>
        /// <param name="path">A relative asset path or a qualified <c>owner:path</c> reference.</param>
        /// <param name="cancellationToken">A token that can cancel waiting for the model.</param>
        /// <returns>A task that yields a lease, which the caller must dispose when finished with the model.</returns>
        /// <remarks>The glTF must embed its buffers and images.</remarks>
        /// <exception cref="InvalidDataException">The asset cannot be read or imported.</exception>
        /// <exception cref="OperationCanceledException">The wait was canceled.</exception>
        public Task<ModelLease> LoadModelAsync(string path, CancellationToken cancellationToken = default) =>
            _cache.AcquireAsync(AssetReference.Parse(_owner, path), cancellationToken);

        /// <summary>Instantiates a loaded model under a Unity transform.</summary>
        /// <param name="model">A lease for the model to instantiate.</param>
        /// <param name="parent">The Unity parent for the model's root.</param>
        /// <returns>The instance, which the caller must dispose on the game thread when it is no longer needed.</returns>
        /// <exception cref="InvalidOperationException">The call is on a thread other than the game thread.</exception>
        public UnityModelInstance InstantiateModel(ModelLease model, UnityEngine.Transform parent)
        {
            if (Environment.CurrentManagedThreadId != _gameThread)
            {
                throw new InvalidOperationException("Unity models must be instantiated on the game thread.");
            }
            return new UnityModelInstance(model.Asset, parent);
        }

        /// <summary>Evicts a model from the cache so the next load imports it again.</summary>
        /// <param name="path">The path relative to this mod's asset root.</param>
        /// <remarks>Existing leases keep their imported model.</remarks>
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
