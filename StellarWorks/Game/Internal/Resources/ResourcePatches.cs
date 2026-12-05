using HarmonyLib;
using Managers.Server;
using Ships;
using Ships.Cables;
using Ships.Cables.Power;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Model.State;
using Ships.Physics.Forces;
using UnityEngine;

namespace StellarWorks.Game.Internal.Resources
{
    internal static class ResourcePatches
    {
        private static AccessTools.FieldRef<ConnectionsTracker, ConnectionGroupMap> _powerMap = null!;
        internal static ConnectionGroupMap? PowerGroups(ConnectionsTracker tracker) => _powerMap(tracker);

        internal static void DescribePower(PatchPlan plan)
        {
            _powerMap = AccessTools.FieldRefAccess<ConnectionsTracker, ConnectionGroupMap>(
                PatchTargets.Field(typeof(ConnectionsTracker), "PowerGroupMap", typeof(ConnectionGroupMap)));
            var tracker = typeof(PowerServerTracker);
            var group = typeof(PowerGroupServerState);
            PatchTargets.Getter(typeof(TrackedShipServer), nameof(TrackedShipServer.IsRigidbodyLoaded), typeof(bool));
            PatchTargets.Field(tracker, "_powerState", typeof(Dictionary<uint, PowerGroupServerState>));
            foreach (var field in new[] { nameof(PowerGroupServerState.TotalPowerNeeded), nameof(PowerGroupServerState.TotalPowerProductionCapacity),
                         nameof(PowerGroupServerState.TotalPowerTransfer), nameof(PowerGroupServerState.NormalizedGeneratorRate),
                         nameof(PowerGroupServerState.NormalizedConsumerRate) })
            {
                PatchTargets.Field(group, field, typeof(float));
            }

            var connections = typeof(ConnectionsServerTracker);
            var driver = PatchTargets.OriginalCode(PatchTargets.Method(typeof(WorldPhysicsServerUpdater), "UpdateShipParts", typeof(void), typeof(float)));
            var prepare = Call(driver, connections, nameof(ConnectionsServerTracker.PrepareConnectionsBeforeTransfers));
            var demand = Call(driver, typeof(TrackedShipServer), nameof(TrackedShipServer.WritePowerRequests));
            var production = Call(driver, typeof(TrackedShipServer), nameof(TrackedShipServer.PreparePowerProducers));
            var calculate = PatchTargets.Method(connections, nameof(ConnectionsServerTracker.CalculatePowerTransfers), typeof(void), typeof(float));
            var solve = PatchTargets.UniqueCall(driver, calculate);
            if (!(prepare < demand && demand < production && production < solve))
            {
                throw new InvalidOperationException("The native power driver no longer prepares, collects and solves in the audited order.");
            }

            var target = PatchTargets.Method(tracker, nameof(PowerServerTracker.UpdatePowerTransfers), typeof(void), typeof(float));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(calculate), target);
            var step = PatchTargets.OriginalCode(target);
            var allocation = PatchTargets.UniqueCall(step, PatchTargets.Method(group, nameof(PowerGroupServerState.CalculateEffectivePowerTransfer), typeof(void)));
            var cables = PatchTargets.UniqueCall(step, PatchTargets.Method(typeof(CablesServerTracker), nameof(CablesServerTracker.UpdatePowerCableState),
                typeof(void), typeof(uint), typeof(CablePowerState)));
            if (allocation >= cables)
            {
                throw new InvalidOperationException("The native power step no longer solves before publishing cable watts.");
            }
            plan.Add(target, typeof(ResourcePatches), prefix: nameof(BeforePower), postfix: nameof(AfterPower));
        }

        internal static void DescribeThrust(PatchPlan plan) =>
            plan.Add(PatchTargets.Method(typeof(ShipThrust), "CalculateShipThrustForce",
                typeof(Vector3), typeof(IShipStateRead)), typeof(ResourcePatches), postfix: nameof(AddThrust));

        private static int Call(List<CodeInstruction> code, Type owner, string name) =>
            PatchTargets.UniqueCall(code, PatchTargets.Method(owner, name, typeof(void), typeof(float)));

        private static void BeforePower(PowerServerTracker __instance, float __0, out NativePowerAdapter? __state)
        {
            __state = null;
            var game = GameBootstrap.Current;
            if (game is not { WorldFailurePending: false, World: { Authority: true } world } || world.Resources.Power is not { } power)
            {
                return;
            }
            try
            {
                world.Resources.RefreshTopology();
                world.Resources.BeforePower(world, __0);
                if (power.Prepare(__instance, __0))
                {
                    __state = power;
                }
            }
            catch (Exception error)
            {
                game.FailWorld($"StellarWorks power preparation failed: {error}");
            }
        }

        private static void AfterPower(float __0, NativePowerAdapter? __state,
            Dictionary<uint, PowerGroupServerState> ____powerState, bool __runOriginal)
        {
            if (__state == null)
            {
                return;
            }
            if (!__runOriginal)
            {
                GameBootstrap.Current?.FailWorld("Another native patch skipped the power allocation step after accepting StellarWorks resource offers.");
                return;
            }
            try
            {
                __state.Finish(____powerState, __0);
            }
            catch (Exception error)
            {
                GameBootstrap.Current?.FailWorld($"StellarWorks power settlement failed: {error}");
            }
        }

        private static void AddThrust(IShipStateRead __0, ref Vector3 __result)
        {
            if (GameBootstrap.Current is { WorldFailurePending: false, World: { Authority: true } world })
            {
                __result += world.Thrust(__0);
            }
        }
    }
}
