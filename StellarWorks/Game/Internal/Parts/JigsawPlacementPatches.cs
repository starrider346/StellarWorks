using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Core.Services;
using Core.Utils;
using HarmonyLib;
using Ships;
using Ships.Interface.Model.Placement;
using Ships.Interface.Services;
using Ships.Interface.Settings;
using Ships.Physics.Utils;
using Ships.Services;
using StellarWorks.API;
using StellarWorks.Game.Assets;
using StellarWorks.Gameplay;
using StellarWorks.Parts;
using Tools.Build;
using Tools.Build.Model;
using Tools.Common;
using UnityEngine;
using UnityEngine.InputSystem;
using WorldTracking.Interface.Values;
using NativePartContext = Ships.Interface.Model.Parts.PartContext;

namespace StellarWorks.Game.Internal
{
    internal static class JigsawPlacementPatches
    {
        private const float BuildReach = 5f;
        private const float AimRadius = .19f;
        private const double PreviewFreshness = .25;
        private const int WindowsShiftKey = 0x10;
        private static readonly FloatingPartPlacement ShipOrigin = new(Vector3.zero, PartOrientation.Forward, PartOrientation.Up);
        private static ConditionalWeakTable<PartPreview, PreviewState> _previews = new();

        private readonly record struct Target(TrackedShipClient Ship, IShipPartPlacements Proxy, PlacedJigsawEndpoint Point);

        private sealed class PreviewState
        {
            internal PartSettings? Settings;
            internal int Node = -1;
            internal int Turns;
            internal uint? SnappedShip;
            internal JigsawEndpoint? AimedConnector;
            internal double DetectedAt = double.NegativeInfinity;
            internal CameraPhysicsData Camera;
            internal Quaternion? PreviewRotation;
            internal readonly JigsawConnections Connections = new();

            internal bool Fresh => Time.unscaledTimeAsDouble - DetectedAt < PreviewFreshness;

            internal void ClearTarget()
            {
                SnappedShip = null;
                AimedConnector = null;
                PreviewRotation = null;
                DetectedAt = double.NegativeInfinity;
            }
        }

        internal static void Describe(PatchPlan plan)
        {
            var owner = typeof(JigsawPlacementPatches);
            var preview = typeof(PartPreview);
            PatchTargets.Field(preview, "_actualPreviewSettings", typeof(PartSettings));
            PatchTargets.Field(preview, "_objectPreview", typeof(GameObject));
            PatchTargets.Field(preview, "_currentPreviewPos", typeof(Vector3));
            PatchTargets.Field(preview, "_previewTargetPos", typeof(Vector3));

            var update = PatchTargets.Method(preview, "UpdatePlacement", typeof(void), typeof(CameraPhysicsData));
            DetectionCall(PatchTargets.OriginalCode(update));
            plan.Add(update, owner, transpiler: nameof(UseJigsawDetection), postfix: nameof(UpdatePreview));
            plan.Add(PatchTargets.Method(preview, nameof(PartPreview.Rotate), typeof(void), typeof(float)), owner, prefix: nameof(Rotate));
            plan.Add(PatchTargets.Method(preview, nameof(PartPreview.GetPlacement), typeof(PreviewPlacement)), owner, postfix: nameof(CheckPlacement));
            plan.Add(PatchTargets.Method(preview, nameof(PartPreview.HidePreview), typeof(void)), owner, postfix: nameof(HidePreview));
            plan.Add(PatchTargets.Method(preview, "DestroyPreview", typeof(void)), owner, postfix: nameof(DestroyPreview));
        }

        internal static void EndWorld() => _previews = new();

        private static int DetectionCall(IReadOnlyList<CodeInstruction> code)
        {
            var detector = PatchTargets.Method(typeof(PartPreviewDetection), nameof(PartPreviewDetection.CalculateSnapDetectionUpdate),
                typeof(SnapDetectionResults), typeof(SnapDetectionState), typeof(CameraPhysicsData));
            var index = PatchTargets.UniqueCall(code, detector);
            if (code[index].opcode != OpCodes.Callvirt || code[index].blocks.Count != 0)
            {
                throw new InvalidOperationException("The native build preview detection call has changed.");
            }
            return index;
        }

        private static IEnumerable<CodeInstruction> UseJigsawDetection(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var index = DetectionCall(code);
            var call = code[index];
            code.Insert(index, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(call));
            call.opcode = OpCodes.Call;
            call.operand = AccessTools.DeclaredMethod(typeof(JigsawPlacementPatches), nameof(Detect));
            return code;
        }

        private static NativePart? SelectedPart(PartSettings? settings) =>
            settings != null && GameBootstrap.Current?.Factory?.TryGet(settings, out var part) == true &&
            part.Definition.Surface == PlacementSurface.Jigsaw ? part : null;

        private static PreviewState State(PartPreview preview, PartSettings settings)
        {
            if (_previews.TryGetValue(preview, out var state) && ReferenceEquals(state.Settings, settings))
            {
                return state;
            }
            _previews.Remove(preview);
            state = new PreviewState { Settings = settings };
            _previews.Add(preview, state);
            return state;
        }

        private static SnapDetectionResults Detect(PartPreviewDetection detector, SnapDetectionState nativeState,
            CameraPhysicsData camera, PartPreview preview)
        {
            var part = SelectedPart(nativeState.PartSettings);
            if (part == null)
            {
                return detector.CalculateSnapDetectionUpdate(nativeState, camera);
            }

            var state = State(preview, part.Settings);
            var previousShip = state.SnappedShip;
            state.ClearTarget();
            state.Camera = camera;
            state.DetectedAt = Time.unscaledTimeAsDouble;
            var result = new SnapDetectionResults { pos = camera.CameraPos + camera.Direction * (BuildReach / 2) };
            var game = GameBootstrap.Current;
            if (game?.World?.View.State != WorldState.Loaded || ServiceLocator.GetService<ShipsClientTracker>() is not { } ships)
            {
                return result;
            }

            var nodes = part.Geometry.JigsawNodes;
            if (FindTarget(game.Factory, ships, nodes, camera, state.Connections) is not { } target)
            {
                return result;
            }
            var point = target.Point.Endpoint;
            state.AimedConnector = point;
            if (state.Node < 0 || nodes[state.Node].Id != point.Id)
            {
                state.Node = NextNode(nodes, point.Id, -1, 1);
            }
            if (!NativeJigsawPlacement.TryAttach(point, nodes[state.Node], state.Turns, out var placement))
            {
                return result;
            }

            state.PreviewRotation = target.Proxy.ToWorldRotation(placement.Rotation);
            result.pos = target.Proxy.ToWorldPos(placement);
            var bounds = part.Settings.Bounds;
            bounds.extents = Vector3.Max(Vector3.zero, bounds.extents - Vector3.one * ShipPartPlacementPhysicsQuery.ServerPlacementTolerance);
            if (!state.Connections.CanPlace(part.Geometry.JigsawEndpoints, NativeJigsawPlacement.Pose(placement)) ||
                !target.Proxy.IsFloatingPlacementFree(placement, bounds, null))
            {
                return result;
            }

            if (previousShip != target.Ship.Id)
            {
                preview.ResetSnap();
            }
            state.SnappedShip = target.Ship.Id;
            result.IsSnapped = true;
            result.placement = placement;
            result.shipPartsProxy = target.Proxy;
            return result;
        }

        private static Target? FindTarget(NativePartFactory factory, ShipsClientTracker ships, IReadOnlyList<JigsawEndpoint> nodes,
            CameraPhysicsData camera, JigsawConnections connections)
        {
            Target? best = null;
            var bestScore = (float.PositiveInfinity, 0f, 0u, (ushort)0, 0);
            TrackedShipClient? readShip = null;
            Collider? aimed = ClientScene.PhysicsScene.Raycast(camera.CameraPos, camera.Direction, out var hit, BuildReach,
                RaycastMasks.BuildDetectionLayer, QueryTriggerInteraction.Ignore) ? hit.collider : null;
            foreach (var ship in ships.Ships)
            {
                if (ship.IsShipDestroyed || !ship.IsVisualLoaded || !ship.IsRigidbodyLoaded || ship.GetPartPlacements() is not { } proxy)
                {
                    continue;
                }
                NativeJigsawPlacement.ReadConnections(connections, factory, ship);
                readShip = ship;
                if (connections.Endpoints.Count == 0)
                {
                    continue;
                }
                if (aimed != null)
                {
                    PlacedJigsawEndpoint? anchor = null;
                    foreach (var point in connections.Endpoints)
                    {
                        if (!point.Endpoint.ExtendChainOnAim || !nodes.Any(node => node.Id == point.Endpoint.Id) ||
                            !ShipPartsTagDetection.ColliderIsPart(aimed, new NativePartContext(ship.Id, point.PartId)))
                        {
                            continue;
                        }
                        if (anchor.HasValue)
                        {
                            return null;
                        }
                        anchor = point;
                    }
                    if (anchor is { } start)
                    {
                        return connections.ChainTail(start) is { } end ? new Target(ship, proxy, end) : null;
                    }
                }
                var origin = proxy.ToWorldPos(ShipOrigin);
                var rotation = proxy.ToWorldRotation(Quaternion.identity);
                foreach (var point in connections.Endpoints)
                {
                    if (!point.Endpoint.IsPoint)
                    {
                        continue;
                    }
                    var position = origin + rotation * UnityModels.Vector(point.Endpoint.Pose.Position);
                    var delta = position - camera.CameraPos;
                    var along = Vector3.Dot(delta, camera.Direction);
                    var distanceSquared = delta.sqrMagnitude;
                    if (!(along > .05f && distanceSquared <= BuildReach * BuildReach))
                    {
                        continue;
                    }
                    var off = (delta - camera.Direction * along).sqrMagnitude;
                    if (off > AimRadius * AimRadius)
                    {
                        continue;
                    }

                    var score = (off / (along * along), distanceSquared, ship.Id, point.PartId, point.Index);
                    if (score.CompareTo(bestScore) >= 0 || !nodes.Any(node => node.Id == point.Endpoint.Id) ||
                        connections.IsOccupied(point) || !Visible(camera.CameraPos, delta, position, ship.Id, point.PartId))
                    {
                        continue;
                    }
                    bestScore = score;
                    best = new Target(ship, proxy, point);
                }
            }

            if (best is { } target && !ReferenceEquals(target.Ship, readShip))
            {
                NativeJigsawPlacement.ReadConnections(connections, factory, target.Ship);
            }
            return best;
        }

        private static bool Visible(Vector3 camera, Vector3 delta, Vector3 point, uint ship, ushort part)
        {
            if (!ClientScene.PhysicsScene.Raycast(camera, delta.normalized, out var hit, Mathf.Max(0f, delta.magnitude - .02f),
                    RaycastMasks.BuildDetectionLayer, QueryTriggerInteraction.Ignore))
            {
                return true;
            }
            return ShipPartsTagDetection.ColliderIsPart(hit.collider, new NativePartContext(ship, part)) &&
                (hit.point - point).sqrMagnitude <= .30f * .30f;
        }

        private static bool Rotate(PartPreview __instance, float __0, PartSettings? ____actualPreviewSettings, GameObject? ____objectPreview)
        {
            var part = SelectedPart(____actualPreviewSettings);
            if (part == null)
            {
                return true;
            }
            if (__0 == 0 || !float.IsFinite(__0) || !Application.isFocused || ____objectPreview == null || !____objectPreview.activeInHierarchy)
            {
                return false;
            }

            var state = State(__instance, part.Settings);
            var step = __0 > 0 ? 1 : -1;
            if (ShiftHeld())
            {
                if (!state.Fresh || state.AimedConnector is not { } connector)
                {
                    return false;
                }
                state.Node = NextNode(part.Geometry.JigsawNodes, connector.Id, state.Node, step);
            }
            else
            {
                if (state.Fresh && state.AimedConnector?.ForcedRollDegrees != null)
                {
                    return false;
                }
                var turns = JigsawPlacement.TurnsPerRevolution;
                state.Turns = (state.Turns + step + turns) % turns;
            }

            if (state.Fresh)
            {
                __instance.UpdatePhysics(state.Camera);
            }
            return false;
        }

        private static bool ShiftHeld()
        {
            foreach (var device in InputSystem.devices)
            {
                if (device is Keyboard keyboard && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed))
                {
                    return true;
                }
            }

            return Application.platform == RuntimePlatform.WindowsPlayer && GetAsyncKeyState(WindowsShiftKey) < 0;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        private static int NextNode(IReadOnlyList<JigsawEndpoint> nodes, ContentId connector, int current, int step)
        {
            for (var checkedNodes = 0; checkedNodes < nodes.Count; checkedNodes++)
            {
                current = (current + step + nodes.Count) % nodes.Count;
                if (nodes[current].Id == connector)
                {
                    return current;
                }
            }
            return -1;
        }

        private static void UpdatePreview(PartPreview __instance, PartSettings? ____actualPreviewSettings,
            ref Vector3 ____currentPreviewPos, Vector3 ____previewTargetPos, GameObject? ____objectPreview)
        {
            if (!_previews.TryGetValue(__instance, out var state) || !ReferenceEquals(state.Settings, ____actualPreviewSettings) || !state.Fresh)
            {
                return;
            }
            ____currentPreviewPos = ____previewTargetPos;
            if (state.PreviewRotation is { } rotation && ____objectPreview != null)
            {
                ____objectPreview.transform.rotation = rotation;
            }
        }

        private static void CheckPlacement(PartPreview __instance, PartSettings? ____actualPreviewSettings, ref PreviewPlacement? __result)
        {
            if (SelectedPart(____actualPreviewSettings) != null &&
                (__result is not SnappedPreviewPlacement { FloatingPartPlacement: not null } snapped ||
                 !_previews.TryGetValue(__instance, out var state) || !state.Fresh || state.SnappedShip != snapped.ShipId))
            {
                __result = null;
            }
        }

        private static void HidePreview(PartPreview __instance)
        {
            if (_previews.TryGetValue(__instance, out var state))
            {
                state.ClearTarget();
            }
        }

        private static void DestroyPreview(PartPreview __instance) => _previews.Remove(__instance);
    }
}
