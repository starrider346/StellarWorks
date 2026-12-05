using System.Numerics;
using StellarWorks.API;

namespace StellarWorks.Parts
{
    internal readonly record struct JigsawPose(Vector3 Position, Quaternion Rotation);

    internal readonly record struct JigsawEndpoint(ContentId Id, JigsawPose Pose, bool IsPoint, bool IsNode)
    {
        internal Vector3 Normal => Vector3.Transform(Vector3.UnitZ, Pose.Rotation);
        internal float? ForcedRollDegrees { get; init; }
        internal bool ExtendChainOnAim { get; init; }

        internal JigsawEndpoint OnPart(JigsawPose part) => this with
        {
            Pose = new JigsawPose(part.Position + Vector3.Transform(Pose.Position, part.Rotation),
                Quaternion.Normalize(part.Rotation * Pose.Rotation))
        };
    }

    internal static class JigsawPlacement
    {
        internal const int TurnsPerRevolution = 4;
        private const float PositionToleranceSquared = .01f * .01f;
        private const float NormalDotLimit = .9999985f;
        private const float RotationDotLimit = .9999996f;
        private static readonly Quaternion FaceToFace = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);

        internal static Quaternion AttachRotation(JigsawEndpoint point, JigsawEndpoint node, int turns) =>
            Quaternion.Normalize(MatingFrame(point, turns) * Quaternion.Conjugate(node.Pose.Rotation));

        private static Quaternion MatingFrame(JigsawEndpoint point, int turns)
        {
            var degrees = point.ForcedRollDegrees ?? turns * 90f;
            var roll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * (MathF.PI / 180f));
            return point.Pose.Rotation * roll * FaceToFace;
        }

        internal static bool AcceptsRoll(JigsawEndpoint point, JigsawEndpoint placedNode)
        {
            var options = point.ForcedRollDegrees.HasValue ? 1 : TurnsPerRevolution;
            for (var turn = 0; turn < options; turn++)
            {
                if (SameRotation(MatingFrame(point, turn), placedNode.Pose.Rotation))
                {
                    return true;
                }
            }
            return false;
        }

        internal static Vector3 AttachOrigin(JigsawEndpoint point, JigsawEndpoint node, Quaternion rotation) =>
            point.Pose.Position - Vector3.Transform(node.Pose.Position, rotation);

        internal static bool SameEndpoint(JigsawEndpoint first, JigsawEndpoint second) =>
            first.Id == second.Id && first.Pose == second.Pose;

        internal static bool Mates(JigsawEndpoint first, JigsawEndpoint second) =>
            first.Id == second.Id && (first.IsPoint && second.IsNode || first.IsNode && second.IsPoint) &&
            Vector3.DistanceSquared(first.Pose.Position, second.Pose.Position) <= PositionToleranceSquared &&
            Vector3.Dot(first.Normal, second.Normal) <= -NormalDotLimit;

        internal static bool SameRotation(Quaternion first, Quaternion second) => MathF.Abs(Quaternion.Dot(first, second)) >= RotationDotLimit;

        internal static bool SamePosition(Vector3 first, Vector3 second) => Vector3.DistanceSquared(first, second) <= PositionToleranceSquared;
    }

    internal readonly record struct PlacedJigsawEndpoint(ushort PartId, int Index, JigsawEndpoint Endpoint);

    internal sealed class JigsawConnections
    {
        private readonly List<PlacedJigsawEndpoint> _endpoints = new();
        internal IReadOnlyList<PlacedJigsawEndpoint> Endpoints => _endpoints;

        internal void Clear() => _endpoints.Clear();

        internal void Add(ushort partId, IReadOnlyList<JigsawEndpoint> endpoints, JigsawPose pose)
        {
            for (var index = 0; index < endpoints.Count; index++)
            {
                _endpoints.Add(new PlacedJigsawEndpoint(partId, index, endpoints[index].OnPart(pose)));
            }
        }

        internal bool IsOccupied(PlacedJigsawEndpoint point)
        {
            foreach (var other in _endpoints)
            {
                if (other.PartId != point.PartId && JigsawPlacement.Mates(point.Endpoint, other.Endpoint))
                {
                    return true;
                }
            }
            return false;
        }

        internal PlacedJigsawEndpoint? ChainTail(PlacedJigsawEndpoint point)
        {
            var visited = new HashSet<ushort>();
            while (visited.Add(point.PartId))
            {
                PlacedJigsawEndpoint? mate = null;
                foreach (var other in _endpoints)
                {
                    if (other.PartId == point.PartId || !JigsawPlacement.Mates(point.Endpoint, other.Endpoint))
                    {
                        continue;
                    }
                    if (mate.HasValue)
                    {
                        return null;
                    }
                    mate = other;
                }
                if (mate is not { } incoming)
                {
                    return point;
                }
                if (!incoming.Endpoint.IsNode || !JigsawPlacement.AcceptsRoll(point.Endpoint, incoming.Endpoint))
                {
                    return null;
                }

                PlacedJigsawEndpoint? continuation = null;
                foreach (var candidate in _endpoints)
                {
                    if (candidate.PartId != incoming.PartId || candidate.Index == incoming.Index ||
                        !candidate.Endpoint.ExtendChainOnAim || candidate.Endpoint.Id != point.Endpoint.Id)
                    {
                        continue;
                    }
                    continuation = candidate;
                    break;
                }
                if (continuation is not { } next)
                {
                    return null;
                }
                point = next;
            }
            return null;
        }

        internal bool CanPlace(IReadOnlyList<JigsawEndpoint> endpoints, JigsawPose pose)
        {
            foreach (var endpoint in endpoints)
            {
                var candidate = endpoint.OnPart(pose);
                ushort? attachedPart = null;
                foreach (var other in _endpoints)
                {
                    if (!JigsawPlacement.Mates(candidate, other.Endpoint))
                    {
                        continue;
                    }
                    if (other.Endpoint.IsPoint && IsOccupied(other))
                    {
                        return false;
                    }
                    if (candidate.IsPoint && attachedPart.HasValue && attachedPart.Value != other.PartId)
                    {
                        return false;
                    }
                    attachedPart = other.PartId;
                }
            }

            return true;
        }
    }
}
