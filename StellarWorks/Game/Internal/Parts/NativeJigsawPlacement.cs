using Ships;
using Ships.Interface.Model.Placement;
using StellarWorks.Game.Assets;
using StellarWorks.Parts;
using UnityEngine;
using MathQuaternion = System.Numerics.Quaternion;

namespace StellarWorks.Game.Internal
{
    internal static class NativeJigsawPlacement
    {
        private static readonly PartOrientation[] Orientations = (PartOrientation[])Enum.GetValues(typeof(PartOrientation));

        internal static void ReadConnections(JigsawConnections connections, NativePartFactory factory, TrackedShip ship)
        {
            connections.Clear();
            foreach (var part in ship.StatefulParts)
            {
                if (!factory.TryGet(part.Settings, out var native) || native.Geometry.JigsawEndpoints.Count == 0)
                {
                    continue;
                }
                connections.Add(part.Id, native.Geometry.JigsawEndpoints, Pose(part.LocalPosition, part.LocalRotation));
            }
        }

        internal static bool TryAttach(JigsawEndpoint point, JigsawEndpoint node, int turns, out FloatingPartPlacement placement)
        {
            placement = default;
            var desiredRotation = JigsawPlacement.AttachRotation(point, node, turns);
            var unityRotation = UnityModels.Rotation(desiredRotation);
            var forwardVector = unityRotation * Vector3.forward;
            var forward = PartOrientationHelper.SnapAnyOrientation(forwardVector);
            var up = PartOrientationHelper.SnapAnyOrientation(unityRotation * Vector3.up);
            var native = new FloatingPartPlacement(Vector3.zero, forward, up);
            if (!JigsawPlacement.SameRotation(desiredRotation, Rotation(native.Rotation)))
            {
                var found = false;
                var nativeForward = forward.GetVector3();
                if (Vector3.Dot(forwardVector, nativeForward) < .9999985f)
                {
                    return false;
                }
                foreach (var alternative in Orientations)
                {
                    if (Mathf.Abs(Vector3.Dot(nativeForward, alternative.GetVector3())) >= .999f)
                    {
                        continue;
                    }
                    native.UpOrientation = alternative;
                    if (!JigsawPlacement.SameRotation(desiredRotation, Rotation(native.Rotation)))
                    {
                        continue;
                    }
                    found = true;
                    break;
                }
                if (!found)
                {
                    return false;
                }
            }

            var rotation = Rotation(native.Rotation);
            native.Coord = UnityModels.Vector(JigsawPlacement.AttachOrigin(point, node, rotation));
            if (!JigsawPlacement.Mates(point, node.OnPart(Pose(native))))
            {
                return false;
            }
            placement = native;
            return true;
        }

        internal static bool Authorize(NativePartFactory factory, NativePart part, TrackedShipServer ship, FloatingPartPlacement placement)
        {
            if (ship.IsShipDestroyed || !Orientations.Contains(placement.ForwardOrientation) || !Orientations.Contains(placement.UpOrientation))
            {
                return false;
            }
            var requested = Pose(placement);
            var connections = new JigsawConnections();
            ReadConnections(connections, factory, ship);
            foreach (var node in part.Geometry.JigsawNodes)
            {
                var placedNode = node.OnPart(requested);
                foreach (var point in connections.Endpoints)
                {
                    if (!point.Endpoint.IsPoint || !JigsawPlacement.Mates(point.Endpoint, placedNode))
                    {
                        continue;
                    }
                    if (connections.IsOccupied(point))
                    {
                        continue;
                    }
                    var rollCount = point.Endpoint.ForcedRollDegrees.HasValue ? 1 : JigsawPlacement.TurnsPerRevolution;
                    for (var turn = 0; turn < rollCount; turn++)
                    {
                        if (TryAttach(point.Endpoint, node, turn, out var expected) &&
                            expected.ForwardOrientation == placement.ForwardOrientation && expected.UpOrientation == placement.UpOrientation &&
                            JigsawPlacement.SamePosition(Pose(expected).Position, requested.Position))
                        {
                            return connections.CanPlace(part.Geometry.JigsawEndpoints, requested);
                        }
                    }
                }
            }

            return false;
        }

        internal static JigsawPose Pose(FloatingPartPlacement placement) => Pose(placement.LocalPosition, placement.Rotation);

        private static JigsawPose Pose(Vector3 position, Quaternion rotation) =>
            new(new System.Numerics.Vector3(position.x, position.y, position.z), Rotation(rotation));

        private static MathQuaternion Rotation(Quaternion rotation) => new(rotation.x, rotation.y, rotation.z, rotation.w);
    }
}
