using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Settings;
using Ships.Parts.Common;
using StellarWorks.Game.Assets;
using StellarWorks.Parts;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NativePartFactory
    {
        private NativePart Build(PartAsset asset, ushort id)
        {
            var definition = asset.Definition;
            var costs = definition.Costs.Select(Content.Cost).ToList();
            var technologies = Content.Requirements(definition).ToArray();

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
            settings.size = UnityModels.Vector(definition.Size);
            settings.thumbnailRotation = Quaternion.identity;
            settings.internalStateClass = definition.HasNativeStorage ? "StorageState" : "DefaultState";
            settings.customCreationClass = "";
            settings.snappingStyle = definition.Surface switch
            {
                PlacementSurface.Floor => SnappingStyle.PreciseOnFloor,
                PlacementSurface.Wall => SnappingStyle.PreciseOnWall,
                PlacementSurface.Any or PlacementSurface.Jigsaw => SnappingStyle.PreciseOnAny,
                _ => throw new InvalidDataException("Unsupported part placement surface.")
            };
            _buildCost.SetValue(settings, costs);
            settings.part = Child(_holder!.transform, definition.Id.ToString());
            var bounds = BoundsFor(asset.Geometry.Boxes);
            var partBounds = settings.part.AddComponent<ShipPartBounds>();
            partBounds.center = bounds.center;
            partBounds.bounds = bounds.size;

            var visuals = Child(settings.part.transform, "Visuals");
            visuals.AddComponent<DefaultShipPartVisuals>();
            _models!.Instantiate(asset.Model.Asset, visuals.transform, asset.Geometry.ModelOffset);
            foreach (var renderer in visuals.GetComponentsInChildren<Renderer>())
            {
                renderer.forceRenderingOff = true;
            }

            BuildSockets(settings.part.transform, asset.Geometry, definition);
            BuildInteraction(asset, settings.part.transform, bounds);

            Texture2D? icon = null;
            if (asset.Icon != null)
            {
                icon = UnityModels.ReadTexture(asset.Icon, definition.Id + " icon", linear: false);
                _owned.Add(icon);
            }
            return new NativePart(asset, settings, technologies, icon);
        }

        private void BuildInteraction(PartAsset asset, Transform part, Bounds bounds)
        {
            var panel = asset.Model.Asset.FindUniqueNode("Interaction_Panel");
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
                    target.transform.localPosition = panel == null
                        ? new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * .68f, bounds.max.z + .07f)
                        : UnityModels.Vector(System.Numerics.Vector3.Transform(System.Numerics.Vector3.Zero,
                            panel.PartTransform * asset.Geometry.ModelOffset));
                    var sphere = target.AddComponent<SphereCollider>();
                    sphere.radius = .22f;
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
            var low = Vector3.one * float.PositiveInfinity;
            var high = Vector3.one * float.NegativeInfinity;
            foreach (var shape in shapes)
            {
                var center = UnityModels.Vector(shape.Center);
                var rotation = UnityModels.Rotation(shape.Rotation);
                var half = UnityModels.Vector(shape.Size) * .5f;
                for (var index = 0; index < 8; index++)
                {
                    var corner = new Vector3((index & 1) != 0 ? half.x : -half.x,
                        (index & 2) != 0 ? half.y : -half.y, (index & 4) != 0 ? half.z : -half.z);
                    var position = center + rotation * corner;
                    low = Vector3.Min(low, position);
                    high = Vector3.Max(high, position);
                }
            }

            var bounds = new Bounds();
            bounds.SetMinMax(low, high);
            return bounds;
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
