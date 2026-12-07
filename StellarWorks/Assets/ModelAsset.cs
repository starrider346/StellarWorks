using System.Numerics;
using SharpGLTF.Schema2;
using StellarWorks.Networking;

namespace StellarWorks.Assets
{
    /// <summary>Describes a node in an imported glTF scene.</summary>
    /// <param name="Name">The authored node name or a generated name for an unnamed node.</param>
    /// <param name="LocalTransform">The transform relative to the parent in game coordinates.</param>
    /// <param name="PartTransform">The accumulated transform relative to the model origin in game coordinates.</param>
    /// <param name="Children">The node's immediate descendants.</param>
    public sealed record ModelNode(string Name, Matrix4x4 LocalTransform, Matrix4x4 PartTransform,
        IReadOnlyList<ModelNode> Children)
    {
        internal Node Source { get; init; } = null!;
    }

    /// <summary>Represents the imported default scene of a static glTF asset.</summary>
    public sealed class ModelAsset
    {
        private readonly Dictionary<string, List<ModelNode>> _nodes = new(StringComparer.Ordinal);

        internal ModelAsset(AssetReference asset, string digest, ModelRoot source)
        {
            Reference = asset;
            Digest = digest;
            var scene = source.DefaultScene ?? throw new InvalidDataException("The glTF has no default scene.");
            Roots = Array.AsReadOnly(scene.VisualChildren.Select(root => ReadNode(root, Matrix4x4.Identity)).ToArray());
            if (!AnyMesh(Roots))
            {
                throw new InvalidDataException("The glTF scene has no renderable mesh.");
            }

            var notes = source.ExtensionsUsed.Select(extension => $"Ignored glTF extension {extension}.").ToList();
            if (source.LogicalAnimations.Count != 0)
            {
                notes.Add("Animations use their authored static pose.");
            }
            if (source.LogicalCameras.Count != 0 || source.LogicalPunctualLights.Count != 0)
            {
                notes.Add("Authored cameras and lights are skipped.");
            }
            Diagnostics = notes.AsReadOnly();
        }

        /// <summary>Gets the reference used to load this model.</summary>
        public AssetReference Reference { get; }
        /// <summary>Gets the root nodes of the default scene.</summary>
        public IReadOnlyList<ModelNode> Roots { get; }
        /// <summary>Gets import notes about authored features that were skipped or simplified.</summary>
        public IReadOnlyList<string> Diagnostics { get; }
        internal string Digest { get; }

        internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".glb" or ".gltf";

        internal static Task<ModelAsset> ImportAsync(AssetReference asset, AssetPaths paths) =>
            Task.Run(() => Import(asset, paths));

        /// <summary>Looks up a node by its unique authored name.</summary>
        /// <param name="name">The case-sensitive name authored in the glTF file.</param>
        /// <returns>The matching model node.</returns>
        /// <exception cref="InvalidDataException">The model contains zero or multiple nodes with this name.</exception>
        public ModelNode GetNode(string name)
        {
            if (!_nodes.TryGetValue(name, out var matches))
            {
                throw new InvalidDataException($"Model '{Reference}' has no node named '{name}'.");
            }
            if (matches.Count != 1)
            {
                throw new InvalidDataException($"Model '{Reference}' has multiple nodes named '{name}'.");
            }
            return matches[0];
        }

        internal ModelNode? FindUniqueNode(string name) =>
            _nodes.TryGetValue(name, out var matches) && matches.Count == 1 ? matches[0] : null;

        private static ModelAsset Import(AssetReference asset, AssetPaths paths)
        {
            try
            {
                var bytes = paths.Read(asset, 64 * 1024 * 1024);
                using var input = new MemoryStream(bytes, writable: false);
                var context = ReadContext.Create(uri =>
                    throw new InvalidDataException($"External glTF resource '{uri}' is prohibited. Embed buffers and images."));
                var source = Path.GetExtension(asset.Path).Equals(".glb", StringComparison.OrdinalIgnoreCase)
                    ? context.ReadBinarySchema2(input) : context.ReadTextSchema2(input);
                var required = source.ExtensionsRequired.ToArray();
                if (required.Length > 0)
                {
                    throw new InvalidDataException($"Required glTF extensions are unsupported: {string.Join(", ", required)}.");
                }
                return new ModelAsset(asset, RegistryTransfer.Digest(bytes), source);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                throw new InvalidDataException($"Cannot import model '{asset}': {error.Message}", error);
            }
        }

        private ModelNode ReadNode(Node source, Matrix4x4 parent, int depth = 0)
        {
            if (depth >= 128)
            {
                throw new InvalidDataException("The glTF hierarchy exceeds 128 nodes in depth.");
            }
            if (source.Skin != null || source.Mesh?.Primitives.Any(p => p.MorphTargetsCount != 0) == true)
            {
                throw new InvalidDataException("Skins and morph targets are outside the static model profile.");
            }

            var mirror = Matrix4x4.CreateScale(-1, 1, 1);
            var local = mirror * source.LocalMatrix * mirror;
            ModelTransforms.Decompose(local);
            var part = local * parent;
            var children = source.VisualChildren.Select(child => ReadNode(child, part, depth + 1)).ToArray();
            var node = new ModelNode(source.Name ?? $"Node_{source.LogicalIndex}", local, part,
                Array.AsReadOnly(children)) { Source = source };
            if (!string.IsNullOrEmpty(source.Name))
            {
                if (!_nodes.TryGetValue(source.Name, out var matches))
                {
                    _nodes.Add(source.Name, matches = new List<ModelNode>());
                }
                matches.Add(node);
            }

            return node;
        }

        private static bool AnyMesh(IEnumerable<ModelNode> nodes) =>
            nodes.Any(node => node.Source.Mesh?.Primitives.Count > 0 || AnyMesh(node.Children));
    }

    internal static class ModelTransforms
    {
        internal static (Vector3 Scale, Quaternion Rotation, Vector3 Position) Decompose(Matrix4x4 matrix)
        {
            if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation) ||
                !Finite(scale) || !Finite(translation) ||
                !float.IsFinite(rotation.LengthSquared()) || scale.X == 0 || scale.Y == 0 || scale.Z == 0)
            {
                throw new InvalidDataException("Expected a finite, invertible glTF node transform without shear.");
            }
            return (scale, rotation, translation);
        }

        private static bool Finite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
