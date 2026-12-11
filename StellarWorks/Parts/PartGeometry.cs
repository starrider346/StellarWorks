using System.Numerics;
using StellarWorks.Assets;

namespace StellarWorks.Parts
{
    /// <summary>Describes a resolved socket on a part, after applying its mounting offset.</summary>
    /// <param name="Id">The socket's local ID.</param>
    /// <param name="Kind">The connection type.</param>
    /// <param name="Slot">The cable slot index, or <see langword="null"/> for a structural socket.</param>
    /// <param name="Position">The resolved position relative to the part origin.</param>
    /// <param name="Rotation">The resolved orientation relative to the part.</param>
    public sealed record PartSocket(string Id, SocketKind Kind, byte? Slot, Vector3 Position, Quaternion Rotation)
    {
        /// <summary>Gets or sets the optional label for the socket.</summary>
        public string? Label { get; init; }
    }

    internal sealed record PartBox(Vector3 Size, Vector3 Center, Quaternion Rotation);
    internal readonly record struct PartBoxSource(Vector3 Size, Vector3 Center, Matrix4x4 ModelTransform);

    internal sealed class PartGeometry
    {
        internal IReadOnlyList<PartBox> Boxes { get; }
        internal IReadOnlyList<PartSocket> Sockets { get; }
        internal IReadOnlyList<JigsawEndpoint> JigsawEndpoints { get; }
        internal IReadOnlyList<JigsawEndpoint> JigsawNodes { get; }
        internal Matrix4x4 ModelOffset { get; }

        internal PartGeometry(PartDefinition definition, ModelAsset? model)
            : this(definition, definition.Colliders.Select(box => new PartBoxSource(box.Size, box.Center,
                box.Node == null ? Matrix4x4.Identity : model!.GetNode(box.Node).PartTransform)))
        {
        }

        internal PartGeometry(PartDefinition definition, IEnumerable<PartBoxSource> boxes)
        {
            if (definition.Mount != null)
            {
                var mount = definition.Sockets.Single(socket => socket.Id == definition.Mount);
                ModelOffset = Matrix4x4.CreateTranslation(-mount.Position) *
                    Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(mount.Rotation));
            }
            else
            {
                ModelOffset = Matrix4x4.Identity;
            }

            Boxes = Array.AsReadOnly(boxes.Select(box =>
            {
                var transform = box.ModelTransform * ModelOffset;
                var (scale, rotation, _) = ModelTransforms.Decompose(transform);
                return new PartBox(box.Size * Vector3.Abs(scale), Vector3.Transform(box.Center, transform), rotation);
            }).ToArray());

            Sockets = Array.AsReadOnly(definition.Sockets.Select(socket =>
            {
                var transform = Matrix4x4.CreateFromQuaternion(socket.Rotation) * Matrix4x4.CreateTranslation(socket.Position);
                var (_, rotation, position) = ModelTransforms.Decompose(transform * ModelOffset);
                return new PartSocket(socket.Id, socket.Kind, socket.Slot, position, rotation) { Label = socket.Label };
            }).ToArray());

            var points = definition.JigsawPoints.Select(point => ResolveEndpoint(point, isPoint: true)).ToArray();
            var nodes = definition.JigsawNodes.Select(node => ResolveEndpoint(node, isPoint: false)).ToArray();
            JigsawNodes = Array.AsReadOnly(nodes);
            JigsawEndpoints = Array.AsReadOnly(points.Select(point => point with
                { IsNode = nodes.Any(node => JigsawPlacement.SameEndpoint(point, node)) })
                .Concat(nodes.Where(node => !points.Any(point => JigsawPlacement.SameEndpoint(point, node))))
                .ToArray());
        }

        private JigsawEndpoint ResolveEndpoint(JigsawEndpointDefinition endpoint, bool isPoint)
        {
            var transform = Matrix4x4.CreateFromQuaternion(endpoint.Rotation) * Matrix4x4.CreateTranslation(endpoint.Position);
            var (_, rotation, position) = ModelTransforms.Decompose(transform * ModelOffset);
            return new JigsawEndpoint(endpoint.Id, new JigsawPose(position, rotation), isPoint, !isPoint)
            {
                ForcedRollDegrees = endpoint.ForcedRollDegrees,
                ExtendChainOnAim = endpoint.ExtendChainOnAim
            };
        }
    }
}
