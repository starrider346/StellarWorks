using Players.Interface.Model;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Settings;
using Ships.Parts.Common;
using StellarWorks.Content;
using StellarWorks.Game.Assets;
using StellarWorks.Parts;
using UnityEngine;
using NativePartInteraction = Ships.Parts.Common.PartInteraction;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NativePartFactory
    {
        private NativePart Build(PartAsset asset, ushort id)
        {
            var definition = asset.Definition;
            var settings = CreateSettings(definition, id);
            var craftingBounds = BuildPrefab(settings, asset);
            Texture2D? icon = null;
            if (asset.Icon != null)
            {
                icon = UnityModels.ReadTexture(asset.Icon, definition.Id + " icon", linear: false);
                _owned.Add(icon);
            }
            return new NativePart(asset, settings, Content.Requirements(definition).ToArray(), icon)
            {
                CraftingInteractionBounds = craftingBounds
            };
        }

        private PartSettings CreateSettings(PartDefinition definition, ushort id)
        {
            var settings = ScriptableObject.CreateInstance<PartSettings>();
            _owned.Add(settings);
            settings.hideFlags = HideFlags.HideAndDontSave;
            settings.name = definition.Id.ToString();
            settings.id = id;
            settings.fullLabel = Content.Localized(definition.Id.Owner, definition.NameKey, definition.Name);
            settings.description = Content.Localized(definition.Id.Owner, definition.DescriptionKey, definition.Description);
            if (definition.DescriptionKey is { } key)
            {
                var separator = key.IndexOf('/');
                if (separator > 0 && separator < key.Length - 1)
                {
                    settings.localizedDescription = new UnityEngine.Localization.LocalizedString(
                        key.Substring(0, separator), key.Substring(separator + 1));
                }
            }
            settings.mass = definition.Mass;
            settings.internalStateClass = definition.HasNativeStorage ? "StorageState" : "DefaultState";
            settings.customCreationClass = "";
            settings.snappingStyle = definition.Surface switch
            {
                PlacementSurface.Floor => SnappingStyle.PreciseOnFloor,
                PlacementSurface.Wall => SnappingStyle.PreciseOnWall,
                PlacementSurface.Any or PlacementSurface.Jigsaw => SnappingStyle.PreciseOnAny,
                _ => throw new InvalidDataException("Unsupported part placement surface.")
            };
            _buildCost.SetValue(settings, definition.Costs.Select(Content.Cost).ToList());
            settings.part = Child(_holder!.transform, definition.Id.ToString());
            return settings;
        }

        private Bounds? BuildPrefab(PartSettings settings, PartAsset asset)
        {
            var part = settings.part.transform;
            Bounds footprint;
            Bounds? craftingBounds = null;
            GameObject visuals;
            if (asset.Definition.NativeModelPartId is { } partId)
            {
                var (stock, model) = LoadNativeVisual(partId);
                settings.size = stock.size;
                settings.thumbnailRotation = stock.thumbnailRotation;
                footprint = stock.Bounds;
                visuals = Object.Instantiate(model, part, false);
                if (asset.Definition.Id == BuiltInCrafting.Bench)
                {
                    var hitbox = MeshBounds(visuals, part);
                    BuildCraftingInteraction(stock, part, hitbox);
                    craftingBounds = hitbox;
                }
            }
            else
            {
                settings.size = UnityModels.Vector(asset.Definition.Size);
                settings.thumbnailRotation = Quaternion.identity;
                footprint = BoundsFor(asset.Geometry.Boxes);
                visuals = Child(part, "Visuals");
                visuals.AddComponent<DefaultShipPartVisuals>();
                _models!.Instantiate(asset.Model!.Asset, visuals.transform, asset.Geometry.ModelOffset);
            }
            var partBounds = settings.part.AddComponent<ShipPartBounds>();
            partBounds.center = footprint.center;
            partBounds.bounds = footprint.size;
            foreach (var renderer in visuals.GetComponentsInChildren<Renderer>())
            {
                renderer.forceRenderingOff = true;
            }

            BuildSockets(part, asset.Geometry, asset.Definition);
            if (craftingBounds == null)
            {
                BuildInteraction(asset, part, footprint);
            }
            return craftingBounds;
        }

        private (PartSettings Settings, GameObject Visual) LoadNativeVisual(ushort partId)
        {
            var settings = UnityEngine.Resources.FindObjectsOfTypeAll<PartSettings>().FirstOrDefault(candidate =>
                candidate != null && candidate.id == partId && candidate.part != null);
            var visual = settings?.part.GetComponentInChildren<DefaultShipPartVisuals>(includeInactive: true);
            if (visual != null && visual.GetComponentsInChildren<Component>(includeInactive: true).All(component =>
                    component is Transform or MeshFilter or MeshRenderer or DefaultShipPartVisuals) &&
                visual.GetComponentsInChildren<MeshFilter>().Any(filter => filter.sharedMesh != null))
            {
                return (settings!, visual.gameObject);
            }

            throw new InvalidDataException($"Native part {partId} has no supported visual prefab in this StellarDrive installation.");
        }

        private void BuildInteraction(PartAsset asset, Transform part, Bounds bounds)
        {
            var panel = asset.Model?.Asset.FindUniqueNode("Interaction_Panel");
            var root = part.GetComponentInChildren<DefaultShipPartInteractions>() ??
                Child(part, "Interactions").AddComponent<DefaultShipPartInteractions>();
            var target = Child(root.transform, "Part interaction");
            try
            {
                target.layer = RequireLayer("Interactable");
                target.tag = "Interactable";
                if (asset.Definition.HasNativeStorage && panel == null)
                {
                    var box = target.AddComponent<BoxCollider>();
                    box.center = bounds.center;
                    box.size = bounds.size + Vector3.one * .02f;
                    box.isTrigger = true;
                }
                else
                {
                    var panelHeight = bounds.min.y + bounds.size.y * .68f;
                    target.transform.localPosition = panel == null
                        ? new Vector3(bounds.center.x, panelHeight, bounds.max.z + .07f)
                        : UnityModels.Vector(System.Numerics.Vector3.Transform(System.Numerics.Vector3.Zero,
                            panel.PartTransform * asset.Geometry.ModelOffset));
                    var sphere = target.AddComponent<SphereCollider>();
                    sphere.radius = PartInteraction.Radius;
                    sphere.isTrigger = true;
                }
                if (asset.Definition.HasNativeStorage)
                {
                    NativePartStorage.ConfigureTarget(target);
                }
                else
                {
                    target.AddComponent<PartInteraction>();
                }
            }
            catch (Exception error)
            {
                Object.DestroyImmediate(target);
                if (asset.Definition.HasNativeStorage)
                {
                    throw;
                }
                _framework.Log($"Part '{asset.Definition.Id}' could not add its native interaction target. {error.Message}");
            }
        }

        private static void BuildCraftingInteraction(PartSettings source, Transform part, Bounds bounds)
        {
            var stock = source.part.GetComponentInChildren<DefaultShipPartInteractions>(includeInactive: true) ??
                throw new InvalidDataException("The native research table has no interaction prefab.");
            var interactions = Object.Instantiate(stock, part, false);
            interactions.name = stock.name;
            var target = interactions.GetComponentInChildren<NativePartInteraction>(includeInactive: true);
            if (target == null || !target.TryGetComponent<BoxCollider>(out var box) ||
                target.Interactions.All(action => action.type != InteractionType.Interact))
            {
                throw new InvalidDataException("The native research table has no supported interaction target.");
            }

            interactions.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            interactions.transform.localScale = Vector3.one;
            target.transform.SetParent(interactions.transform, false);
            target.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            target.transform.localScale = Vector3.one;
            box.center = bounds.center;
            box.size = bounds.size;
            box.isTrigger = true;
            PatchTargets.Field(typeof(NativePartInteraction), "detectionDistance", typeof(float)).SetValue(target, PartInteraction.Reach);
        }

        private static Bounds MeshBounds(GameObject visuals, Transform part)
        {
            Bounds? bounds = null;
            foreach (var filter in visuals.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh is { } mesh && filter.GetComponent<MeshRenderer>() is { enabled: true })
                {
                    bounds = IncludeBounds(bounds, mesh.bounds, part.worldToLocalMatrix * filter.transform.localToWorldMatrix);
                }
            }
            return bounds ?? throw new InvalidDataException("The crafting bench has no rendered meshes for its interaction collider.");
        }

        internal static Transform BuildColliders(NativePart part, Transform parent, PhysicsMaterial material)
        {
            var root = Child(parent, part.Definition.Id + " collision");
            root.layer = RequireLayer("Ship");
            root.tag = "ShipFloatingPart";
            foreach (var shape in part.Geometry.Boxes)
            {
                var child = Child(root.transform, "Box");
                child.layer = root.layer;
                child.tag = root.tag;
                child.transform.SetLocalPositionAndRotation(UnityModels.Vector(shape.Center), UnityModels.Rotation(shape.Rotation));
                var collider = child.AddComponent<BoxCollider>();
                collider.size = UnityModels.Vector(shape.Size);
                collider.sharedMaterial = material;
            }
            return root.transform;
        }

        private static Bounds BoundsFor(IEnumerable<PartBox> shapes)
        {
            Bounds? bounds = null;
            foreach (var shape in shapes)
            {
                var toPart = Matrix4x4.TRS(UnityModels.Vector(shape.Center), UnityModels.Rotation(shape.Rotation), Vector3.one);
                bounds = IncludeBounds(bounds, new Bounds(Vector3.zero, UnityModels.Vector(shape.Size)), toPart);
            }
            return bounds ?? throw new InvalidDataException("A file-backed part requires at least one collider.");
        }

        private static Bounds IncludeBounds(Bounds? combined, Bounds box, Matrix4x4 toPart)
        {
            var min = box.min;
            var max = box.max;
            var result = combined ?? new Bounds(toPart.MultiplyPoint3x4(min), Vector3.zero);
            for (var corner = 0; corner < 8; corner++)
            {
                var x = (corner & 1) == 0 ? min.x : max.x;
                var y = (corner & 2) == 0 ? min.y : max.y;
                var z = (corner & 4) == 0 ? min.z : max.z;
                result.Encapsulate(toPart.MultiplyPoint3x4(new Vector3(x, y, z)));
            }
            return result;
        }

        private static GameObject Child(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            return child;
        }

        private static int RequireLayer(string name)
        {
            var layer = LayerMask.NameToLayer(name);
            if (layer < 0)
            {
                throw new InvalidOperationException($"Missing StellarDrive layer '{name}'.");
            }

            return layer;
        }
    }
}
