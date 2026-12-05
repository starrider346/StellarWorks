using System.Reflection;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Input;
using StellarWorks.Localization;
using StellarWorks.Parts;
using StellarWorks.Persistence;
using StellarWorks.Resources;

namespace StellarWorks.Core
{
    internal sealed class Framework : IDisposable
    {
        private readonly Dictionary<string, ModContext> _mods = new(StringComparer.Ordinal);
        private readonly Dictionary<ContentId, AssetReference> _loadingWallpapers = new();
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly string _globalPath;
        private StorageSession? _global;

        internal Framework(string assetRoot, string globalPath, Action<string> log, Action? preparePersistence)
        {
            Log = log;
            _globalPath = globalPath;
            ConfigurationPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(globalPath))!, "Config");
            Modules = new Modules(log);
            Gameplay = new GameplayServices(this);
            Localization = new LocalizationService(this);
            Input = new InputService(this);
            Console = new ConsoleService(this);
            Modules.Start("core", () => null);
            Modules.Start("gameplay", () => Gameplay, "core");
            Modules.Start("registries", () =>
            {
                Paths = new AssetPaths(assetRoot);
                Paths.Register("stellarworks", typeof(Framework).Assembly);
                Content = new ContentRegistry(Paths, CheckThread);
                Components = new ComponentRegistry();
                Parts = new PartRegistry(Paths, Components, Content);
                return null;
            }, "core");
            Modules.Start("assets", () => Models = new ModelCache(Paths), "registries");
            Modules.Start("configuration", () => null, "core");
            Modules.Start("localization", () => null, "registries", "gameplay");
            Modules.Start("input", () => Input, "configuration", "gameplay");
            Modules.Start("persistence", () =>
            {
                preparePersistence?.Invoke();
                return StartPersistence();
            }, "core");
            Modules.Start("parts", () => null, "registries", "assets");
            Modules.Start("resources", () =>
            {
                ResourceDefinitions.Register(Components);
                return null;
            }, "parts", "gameplay");
        }

        internal Modules Modules { get; }
        internal GameplayServices Gameplay { get; }
        internal InputService Input { get; }
        internal ConsoleService Console { get; }
        internal LocalizationService Localization { get; }
        internal IEnumerable<ModContext> Mods => _mods.Values;
        internal IEnumerable<AssetReference> LoadingWallpapers => _loadingWallpapers.Values;
        internal string ConfigurationPath { get; }
        internal Action<string> Log { get; }
        internal AssetPaths Paths { get; private set; } = null!;
        internal ModelCache Models { get; private set; } = null!;
        internal ComponentRegistry Components { get; private set; } = null!;
        internal ContentRegistry Content { get; private set; } = null!;
        internal PartRegistry Parts { get; private set; } = null!;
        internal WorldSession? World { get; private set; }
        internal bool Frozen { get; private set; }

        private StorageSession StartPersistence()
        {
            using var store = new SqliteDatabase(_globalPath, "global", Guid.Empty);
            store.Verify();
            var (saved, revision) = store.ReadGlobal();
            return _global = new StorageSession(saved, snapshot =>
            {
                using var database = new SqliteDatabase(_globalPath, "global", Guid.Empty);
                revision = database.WriteGlobal(snapshot, revision);
            });
        }

        internal ModContext Register(string id, Assembly? assetAssembly)
        {
            CheckThread();
            if (Frozen)
            {
                throw new InvalidOperationException("Mod registration has closed.");
            }
            ContentId.Segment(id, nameof(id));
            if (id is "native" or "stellarworks" || _mods.ContainsKey(id))
            {
                throw new InvalidOperationException($"Mod namespace '{id}' is already reserved or registered.");
            }
            Paths.Register(id, assetAssembly);
            var mod = new ModContext(this, id);
            _mods.Add(id, mod);
            return mod;
        }

        internal void RegisterLoadingWallpaper(string owner, string id, string path)
        {
            CheckThread();
            if (Frozen)
            {
                throw new InvalidOperationException("Loading wallpaper registration has closed.");
            }

            var key = new ContentId(owner, id);
            var asset = new AssetReference(owner, path);
            var extension = Path.GetExtension(asset.Path).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg"))
            {
                throw new ArgumentException("Loading wallpapers require a PNG or JPEG asset.", nameof(path));
            }
            if (!_loadingWallpapers.TryAdd(key, asset))
            {
                throw new InvalidOperationException($"Duplicate loading wallpaper '{key}'.");
            }
        }

        internal void Freeze()
        {
            CheckThread();
            if (Frozen)
            {
                return;
            }
            Content.Freeze(Parts);
            Frozen = true;
            Parts.Frozen = true;
            Components.Frozen = true;
        }

        internal StorageSession Global =>
            _global ?? throw new InvalidOperationException("StellarWorks global persistence is unavailable.");

        internal WorldSession OpenWorld(OpenedWorld opened, bool authority)
        {
            CheckThread();
            if (World != null)
            {
                throw new InvalidOperationException("A StellarWorks world is already open.");
            }
            var world = new WorldSession(opened, authority, Log, CheckThread);
            try
            {
                if (authority)
                {
                    foreach (var mod in _mods.Values)
                    {
                        world.Storage.Activate(mod.Id, mod.Persistence.Schema);
                    }
                }
                World = world;
                Gameplay.Opening.Publish(new WorldEvent(world.View));
                return world;
            }
            catch
            {
                World = null;
                world.Dispose();
                throw;
            }
        }

        internal void BeginWorldUnload()
        {
            CheckThread();
            if (World?.View is not { State: WorldState.Opening or WorldState.Loaded } view)
            {
                return;
            }
            view.MarkUnloading();
            Input.ReleaseAll();
            Gameplay.Unloading.Publish(new WorldEvent(view));
        }

        internal void EndWorld()
        {
            BeginWorldUnload();
            var world = World;
            if (world == null)
            {
                return;
            }
            World = null;
            try
            {
                world.Dispose();
            }
            finally
            {
                Models?.Trim();
                Gameplay.Unloaded.Publish(new WorldEvent(world.View));
            }
        }

        internal void CheckThread()
        {
            if (Environment.CurrentManagedThreadId != _thread)
            {
                throw new InvalidOperationException("StellarWorks world and registration APIs run on the game thread.");
            }
        }

        public void Dispose()
        {
            if (World != null)
            {
                EndWorld();
            }
            Modules.Dispose();
        }
    }
}
