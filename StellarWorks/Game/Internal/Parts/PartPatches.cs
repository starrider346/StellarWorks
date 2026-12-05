using HarmonyLib;
using Players.Interface.Model;
using Players.Services;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Placement;
using Ships.Interface.Model.State;
using Ships.Interface.Settings;
using Ships.Parts.Common.Model.Reactions;
using Ships.Services;
using Ships.Visuals;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal static class PartPatches
    {
        internal static void Describe(PatchPlan plan)
        {
            var owner = typeof(PartPatches);
            PatchTargets.Getter(typeof(TrackedShip), nameof(TrackedShip.Position), typeof(Vector3));
            PatchTargets.Getter(typeof(TrackedShip), nameof(TrackedShip.Mass), typeof(float));
            PatchTargets.Getter(typeof(TrackedShip), nameof(TrackedShip.PartCount), typeof(int));
            PatchTargets.Getter(typeof(StatefulPart), nameof(StatefulPart.Placement), typeof(IPartPlacement));
            PatchTargets.Field(typeof(ShipPartVisuals), "_floatingParts", typeof(Dictionary<ushort, IShipPartVisual>));
            plan.Add(PatchTargets.Method(typeof(TrackedShipServer), "LoadShipParts", typeof(void), typeof(IShipState)),
                owner, postfix: nameof(Tracked));
            plan.Add(PatchTargets.Method(typeof(ShipsServerTracker), "RemoveShip", typeof(void), typeof(ShipState)),
                owner, postfix: nameof(Untracked));
            plan.Add(PatchTargets.Method(typeof(TrackedShipServer), "AddStatefulPart",
                typeof(ushort), typeof(PartSettings), typeof(IPartPlacement)), owner,
                prefix: nameof(PreparePlacement), postfix: nameof(FinishPlacement), finalizer: nameof(PlacementEnded));
            plan.Add(PatchTargets.Method(typeof(ShipState), "RemoveStatefulPart", typeof(void), typeof(ushort)),
                owner, prefix: nameof(BeforeRemoval), postfix: nameof(Removed));
            plan.Add(PatchTargets.Method(typeof(TrackedShipServer), "UpdateParts", typeof(void), typeof(float)),
                owner, postfix: nameof(ServerTick));
            plan.Add(PatchTargets.Method(typeof(TrackedShipClient), "UpdateVisuals", typeof(void)),
                owner, postfix: nameof(ClientTick));
            plan.Add(PatchTargets.Method(typeof(TrackedShipClient), "Despawn", typeof(void)),
                owner, postfix: nameof(Despawned));
            plan.Add(PatchTargets.Method(typeof(ShipPartVisuals), "AddStatefulPart", typeof(void), typeof(StatefulPart)),
                owner, postfix: nameof(VisualAdded));
            plan.Add(PatchTargets.Method(typeof(ShipPartVisuals), "RemoveStatefulPart", typeof(void), typeof(StatefulPart)),
                owner, postfix: nameof(VisualRemoved));
            plan.Add(PatchTargets.Method(typeof(PlayersServerTracker), "LoadState", typeof(void),
                typeof(IEnumerable<PlayerStateSnapshot>)), owner, postfix: nameof(PlayersLoaded));
        }

        internal static void DescribeOutlines(PatchPlan plan)
        {
            var outline = AccessTools.TypeByName("Outline") ?? throw new TypeLoadException("Outline");
            plan.Add(PatchTargets.Method(outline, "SmoothNormals", typeof(List<Vector3>), typeof(Mesh)),
                typeof(PartPatches), prefix: nameof(SmoothNormals));
        }

        private static NativeWorld? World => GameBootstrap.Current?.World;
        private static void Tracked(TrackedShipServer __instance) => World?.ObserveLoadedShip(__instance);
        private static void Untracked(ShipState __0) => World?.UntrackShip(__0);

        private static void PreparePlacement(TrackedShipServer __instance, PartSettings __0, out NativeWorld.PendingPart? __state) =>
            __state = World?.PreparePlacement(__instance, __0);
        private static void FinishPlacement(TrackedShipServer __instance, ushort __result, NativeWorld.PendingPart? __state, bool __runOriginal)
        {
            if (World is not { Authority: true } world)
            {
                return;
            }
            if (__runOriginal)
            {
                world.FinishPlacement(__instance, __result, __state);
            }
            else if (__state != null)
            {
                world.RollbackPlacement(__state);
            }
        }

        private static void PlacementEnded(Exception? __exception, NativeWorld.PendingPart? __state)
        {
            if (__exception == null || __state == null)
            {
                return;
            }
            World?.RollbackPlacement(__state);
            GameBootstrap.Current?.FailWorld($"StellarWorks part placement failed: {__exception}");
        }

        private static void BeforeRemoval(ShipState __instance, ushort __0, out StatefulPart? __state)
        {
            __state = null;
            if (World != null)
            {
                __instance.TryGetPart(__0, out __state);
            }
        }

        private static void Removed(ShipState __instance, StatefulPart? __state)
        {
            if (__state != null && (!__instance.TryGetPart(__state.Id, out var actual) || !ReferenceEquals(actual, __state)))
            {
                World?.MarkRemoved(__instance, __state);
            }
        }

        private static void ServerTick(TrackedShipServer __instance, float __0) => World?.Tick(true, __instance.Id, __0);
        private static void ClientTick(TrackedShipClient __instance) => World?.Tick(false, __instance.Id, Time.deltaTime);
        private static void Despawned(TrackedShipClient __instance) => World?.DropVisualShip(__instance.Id);
        private static void VisualAdded(ShipPartVisuals __instance, StatefulPart __0,
            Dictionary<ushort, IShipPartVisual> ____floatingParts)
        {
            if (____floatingParts.TryGetValue(__0.Id, out var visual))
            {
                World?.VisualAdded(__instance.ShipId, __0, visual.GameObject.transform);
            }
        }
        private static void VisualRemoved(ShipPartVisuals __instance, StatefulPart __0) =>
            World?.VisualRemoved(new PartAddress(__instance.ShipId, __0.Id));

        private static bool SmoothNormals(Mesh __0, ref List<Vector3> __result)
        {
            if (GameBootstrap.Current?.Factory?.OwnsVisualMesh(__0) != true || !__0.isReadable)
            {
                return true;
            }

            var vertices = __0.vertices;
            var normals = __0.normals;
            if (vertices.Length != normals.Length)
            {
                return true;
            }

            var smoothed = new List<Vector3>(normals);
            foreach (var group in vertices.Select((position, index) => (position, index)).GroupBy(vertex => vertex.position))
            {
                if (group.Count() == 1)
                {
                    continue;
                }
                var normal = Vector3.zero;
                foreach (var vertex in group)
                {
                    normal += normals[vertex.index];
                }
                normal.Normalize();
                foreach (var vertex in group)
                {
                    smoothed[vertex.index] = normal;
                }
            }

            __result = smoothed;
            return false;
        }

        private static void PlayersLoaded(IEnumerable<PlayerStateSnapshot> __0)
        {
            if (World is not { Authority: true } world)
            {
                return;
            }
            foreach (var player in __0)
            {
                world.ObservePlayer(player);
            }
        }
    }
}
