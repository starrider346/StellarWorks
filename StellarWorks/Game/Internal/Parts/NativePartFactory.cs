using System.Reflection;
using System.Text;
using Items.Model;
using Research.Interface.Values;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Settings;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Game.Assets;
using StellarWorks.Networking;
using StellarWorks.Parts;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal
{
    internal sealed record PartAsset(PartDefinition Definition, ModelLease? Model, PartGeometry Geometry, byte[]? Icon)
    {
        internal NativePartSource? NativeSource { get; init; }
    }
    internal sealed record NativePartSource(PartSettings Settings, GameObject Visual, GameObject? Collider);
    internal sealed record NativePart(PartAsset Asset, PartSettings Settings, ResearchSettings[] Research, Texture2D? Icon)
    {
        internal PartDefinition Definition => Asset.Definition;
        internal PartGeometry Geometry => Asset.Geometry;
        internal Bounds? CraftingInteractionBounds { get; init; }
        internal GameObject? NativeColliderTemplate { get; init; }
        internal bool UsesNativeBoundsCollider => Asset.NativeSource != null && NativeColliderTemplate == null && Geometry.ModelOffset.IsIdentity;
    }

    internal sealed partial class NativePartFactory : IDisposable
    {
        private readonly Framework _framework;
        private readonly List<Object> _owned = new();
        private readonly Dictionary<SocketObject, Vector3> _socketPositions = new();
        private readonly Dictionary<CableType, GameObject?> _socketVisuals = new();
        private readonly SortedDictionary<ContentId, PartAsset> _assets = new();
        private readonly Dictionary<ushort, NativePart> _settings = new();
        private readonly Dictionary<ContentId, Task<ModelLease>> _pending = new();
        private readonly List<(Scene Scene, UnityModels Models)> _unloadingModels = new();
        private readonly CancellationTokenSource _shutdown = new();
        private readonly FieldInfo _buildCost = PatchTargets.Field(typeof(PartSettings), "buildingCost", typeof(List<ItemInstance>));
        private readonly FieldInfo _socketId = PatchTargets.Field(typeof(SocketObject), "id", typeof(byte));
        private readonly FieldInfo _socketType = PatchTargets.Field(typeof(SocketObject), "type", typeof(CableType));
        private readonly FieldInfo _socketRelays = PatchTargets.Field(typeof(SocketObject), "relayedSockets", typeof(SocketObject[]));
        private GameObject? _holder;
        private UnityModels? _models;
        private Scene _modelScene;
        private bool _quitting;

        internal NativePartFactory(Framework framework)
        {
            _framework = framework;
            Content = new NativeContent(framework);
            SceneManager.sceneUnloaded += ReleaseSceneModels;
            Application.quitting += OnApplicationQuitting;
        }

        internal NativeContent Content { get; }
        internal IReadOnlyDictionary<ushort, NativePart> Settings => _settings;
        internal bool OwnsVisualMesh(Mesh mesh) => _models?.OwnsMesh(mesh) == true ||
            _unloadingModels.Any(entry => entry.Models.OwnsMesh(mesh));
        internal string? ManifestDigest { get; private set; }

        internal void Preload()
        {
            if (_framework.Frozen)
            {
                return;
            }

            _framework.Freeze();
            foreach (var definition in _framework.Parts.Definitions.Values)
            {
                if (definition.Model is { } model)
                {
                    _pending.Add(definition.Id, _framework.Models.AcquireAsync(model, _shutdown.Token));
                }
            }
        }

        internal void LoadAssets()
        {
            if (ManifestDigest != null)
            {
                return;
            }
            if (!_framework.Frozen)
            {
                Preload();
            }

            try
            {
                foreach (var definition in _framework.Parts.Definitions.Values)
                {
                    var model = definition.Model == null ? null : _pending[definition.Id].GetAwaiter().GetResult();
                    try
                    {
                        var geometry = new PartGeometry(definition, model?.Asset);
                        var icon = definition.Icon == null ? null : _framework.Paths.Read(definition.Icon, 8 * 1024 * 1024);
                        _assets.Add(definition.Id, new PartAsset(definition, model, geometry, icon));
                        if (model != null)
                        {
                            foreach (var message in model.Asset.Diagnostics)
                            {
                                _framework.Log($"Model '{model.Asset.Reference}' for '{definition.Id}': {message}");
                            }
                        }
                    }
                    catch
                    {
                        model?.Dispose();
                        throw;
                    }
                }

                var manifest = _assets.Values.Select(asset => new
                {
                    Id = asset.Definition.Id.ToString(),
                    asset.Definition.Name,
                    asset.Definition.Description,
                    asset.Definition.NameKey,
                    asset.Definition.DescriptionKey,
                    Model = asset.Model?.Asset.Digest,
                    NativeVisual = asset.Definition.NativeModelPartId,
                    Icon = asset.Icon == null ? null : RegistryTransfer.Digest(asset.Icon),
                    asset.Definition.Size,
                    asset.Definition.Mass,
                    asset.Definition.Resistance,
                    asset.Definition.Category,
                    asset.Definition.Surface,
                    asset.Definition.Mount,
                    asset.Definition.Colliders,
                    asset.Definition.Sockets,
                    asset.Definition.SocketRelays,
                    asset.Definition.HasNativeStorage,
                    asset.Definition.Costs,
                    asset.Definition.Research,
                    Components = asset.Definition.Components.Select(component => new
                    {
                        component.Type,
                        Options = new
                        {
                            _framework.Components.Resolve(component.Type).Options.SchemaVersion,
                            _framework.Components.Resolve(component.Type).Options.Role,
                            _framework.Components.Resolve(component.Type).Options.Tick
                        },
                        Configuration = JsonData.Canonical(component.Configuration.ToJson())
                    }),
                    Metadata = JsonData.Canonical(asset.Definition.Metadata.ToJson())
                });
                var content = Content.Manifest();
                var jigsaw = _assets.Values.Where(asset => asset.Geometry.JigsawEndpoints.Count != 0).Select(asset => new
                {
                    Id = asset.Definition.Id.ToString(),
                    Points = asset.Definition.JigsawPoints,
                    Nodes = asset.Definition.JigsawNodes
                }).ToArray();
                var manifestJson = jigsaw.Length == 0
                    ? JsonData.Encode(new { Parts = manifest, Content = content })
                    : JsonData.Encode(new { Parts = manifest, Content = content, Jigsaw = jigsaw });
                ManifestDigest = RegistryTransfer.Digest(Encoding.UTF8.GetBytes(manifestJson));
            }
            catch
            {
                _assets.Clear();
                throw;
            }
        }

        internal void BindParts(IReadOnlyList<RegistryMapping> saved, bool fromServer)
        {
            LoadAssets();
            try
            {
                Content.Bind(saved, fromServer);
                if (_assets.Values.Any(asset => asset.Geometry.Sockets.Any(socket => socket.Kind != SocketKind.Structural)))
                {
                    CacheSocketVisuals();
                }

                _holder = new GameObject("StellarWorks part templates") { hideFlags = HideFlags.HideAndDontSave };
                Object.DontDestroyOnLoad(_holder);
                _modelScene = SceneManager.GetActiveScene();
                _models = new UnityModels();
                foreach (var asset in _assets.Values)
                {
                    var part = Build(asset, checked((ushort)Content.Mappings.Number(RegistryKind.Part, asset.Definition.Id)));
                    _settings.Add(part.Settings.id, part);
                }
                Content.LinkParts(_settings.Values);
            }
            catch
            {
                Clear();
                throw;
            }
        }

        internal bool TryGet(PartSettings settings, out NativePart part) =>
            _settings.TryGetValue(settings.id, out part!) && ReferenceEquals(part.Settings, settings);

        internal void RefreshPresentation()
        {
            Content.RefreshPresentation();
            foreach (var part in _settings.Values)
            {
                var definition = part.Definition;
                part.Settings.fullLabel = Content.Localized(definition.Id.Owner, definition.NameKey, definition.Name);
                part.Settings.description = Content.Localized(definition.Id.Owner, definition.DescriptionKey, definition.Description);
            }
        }

        internal void Clear()
        {
            _settings.Clear();
            _socketPositions.Clear();
            _socketVisuals.Clear();
            foreach (var native in _owned)
            {
                Object.DestroyImmediate(native);
            }
            _owned.Clear();
            if (_holder != null)
            {
                Object.DestroyImmediate(_holder);
            }
            _holder = null;
            if (_models is { } models)
            {
                if (_modelScene.isLoaded)
                {
                    _unloadingModels.Add((_modelScene, models));
                }
                else
                {
                    models.Dispose();
                }
                _models = null;
            }
            Content.Clear();
        }

        private void ReleaseSceneModels(Scene scene)
        {
            for (var index = _unloadingModels.Count - 1; index >= 0; index--)
            {
                var entry = _unloadingModels[index];
                if (entry.Scene != scene)
                {
                    continue;
                }
                _unloadingModels.RemoveAt(index);
                entry.Models.Dispose();
            }
        }

        private void OnApplicationQuitting() => _quitting = true;

        public void Dispose()
        {
            SceneManager.sceneUnloaded -= ReleaseSceneModels;
            Application.quitting -= OnApplicationQuitting;
            Clear();
            if (!_quitting)
            {
                foreach (var entry in _unloadingModels)
                {
                    entry.Models.Dispose();
                }
            }
            _unloadingModels.Clear();
            _shutdown.Cancel();
            foreach (var task in _pending.Values)
            {
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    task.Result.Dispose();
                }
                else if (task.IsFaulted)
                {
                    _ = task.Exception;
                }
                else
                {
                    _ = task.ContinueWith(completed =>
                    {
                        if (completed.Status == TaskStatus.RanToCompletion)
                        {
                            completed.Result.Dispose();
                        }
                        else
                        {
                            _ = completed.Exception;
                        }
                    }, TaskScheduler.Default);
                }
            }

            _pending.Clear();
            _assets.Clear();
            _shutdown.Dispose();
        }
    }
}
