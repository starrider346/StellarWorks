using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Items.Model;
using Managers.Server;
using Ships.Cables;
using Ships.Cables.Fluids;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.StateTypes;
using Ships.Interface.Model.State;

namespace StellarWorks.Game.Internal.Resources
{
    internal static class FluidPatches
    {
        private static AccessTools.FieldRef<ConnectionsTracker, ConnectionGroupMap> _fluidMap = null!;
        private static FieldInfo _state = null!;
        private static MethodInfo _updatePart = null!;

        internal static ConnectionGroupMap? FluidGroups(ConnectionsTracker tracker) => _fluidMap(tracker);

        internal static void Describe(PatchPlan plan)
        {
            if (ItemsConstants.OxygenItemId != 108 || ItemsConstants.EthanolItemId != 111)
            {
                throw new InvalidOperationException("The stock fluid item numbers differ from the resource definitions.");
            }
            _fluidMap = AccessTools.FieldRefAccess<ConnectionsTracker, ConnectionGroupMap>(
                PatchTargets.Field(typeof(ConnectionsTracker), "FluidGroupMap", typeof(ConnectionGroupMap)));
            _state = PatchTargets.Field(typeof(StatefulPart), nameof(StatefulPart.State), typeof(IStatefulPartState));
            _updatePart = PatchTargets.Method(typeof(IShipStateWrite), nameof(IShipStateWrite.UpdatePartState),
                typeof(void), typeof(ushort), typeof(IStatefulPartState));
            var tracker = typeof(FluidsServerTracker);
            PatchTargets.Field(tracker, "_fluidGroupStates", typeof(Dictionary<uint, FluidGroupServerState>));

            var group = typeof(FluidGroupServerState);
            AuditFluidStaging(group);
            var cache = PatchTargets.Method(group, "TryCachePart", typeof(void), typeof(Ships.Interface.Model.Parts.PartContext));
            var container = group.GetNestedType("PartFluidContainer", BindingFlags.NonPublic) ??
                throw new MissingMemberException(group.FullName, "PartFluidContainer");
            var getter = PatchTargets.Getter(container, "State", typeof(IStatefulPartWithFluidContainer));
            var commit = PatchTargets.Method(container, "CommitChanges", typeof(void), typeof(float));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(PatchTargets.Method(group, nameof(FluidGroupServerState.RebuildFluidContainersState),
                typeof(void), typeof(Ships.Cables.Model.ConnectionGroup))), cache);
            AuditStateRead(PatchTargets.OriginalCode(cache), OpCodes.Isinst);
            AuditStateRead(PatchTargets.OriginalCode(getter), OpCodes.Castclass);
            VerifyCommit(PatchTargets.OriginalCode(commit));

            var driver = PatchTargets.OriginalCode(PatchTargets.Method(typeof(WorldPhysicsServerUpdater), "UpdateShipParts", typeof(void), typeof(float)));
            var connections = typeof(ConnectionsServerTracker);
            var collect = PatchTargets.Method(connections, nameof(ConnectionsServerTracker.CalculateFluidTransfers), typeof(void), typeof(float));
            var settle = PatchTargets.Method(connections, nameof(ConnectionsServerTracker.UpdateCableStateAfterPartsUpdate), typeof(void), typeof(float));
            var collectIndex = PatchTargets.UniqueCall(driver, collect);
            var powerIndex = PatchTargets.UniqueCall(driver, PatchTargets.Method(connections, nameof(ConnectionsServerTracker.CalculatePowerTransfers),
                typeof(void), typeof(float)));
            if (!(collectIndex < powerIndex && powerIndex < PatchTargets.UniqueCall(driver, settle)))
            {
                throw new InvalidOperationException("The native fluid settlement no longer follows the power allocation.");
            }
            var requests = PatchTargets.Method(tracker, nameof(FluidsServerTracker.CalculateEffectiveTransfers), typeof(void), typeof(float));
            var balance = PatchTargets.Method(tracker, nameof(FluidsServerTracker.UpdateFluidsContainers), typeof(void), typeof(float));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(collect), requests);
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(settle), balance);
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(balance), PatchTargets.Method(group,
                nameof(FluidGroupServerState.BalanceContainersPressureWithinGroup), typeof(void), typeof(float)));

            var owner = typeof(FluidPatches);
            plan.Add(cache, owner, transpiler: nameof(CacheState));
            plan.Add(getter, owner, transpiler: nameof(ContainerState));
            plan.Add(commit, owner, transpiler: nameof(ContainerCommit));
            plan.Add(requests, owner, prefix: nameof(PrepareRequests));
            plan.Add(balance, owner, prefix: nameof(StageTransfers), postfix: nameof(Balanced));
        }

        private static void AuditFluidStaging(Type group)
        {
            var add = PatchTargets.Method(group, nameof(FluidGroupServerState.AddFluid), typeof(void), typeof(uint), typeof(float));
            var remove = PatchTargets.Method(group, nameof(FluidGroupServerState.RemoveFluid), typeof(void), typeof(float));
            foreach (var method in new[] { add, remove })
            {
                if (PatchTargets.OriginalCode(method).Any(code => code.opcode.FlowControl is not (FlowControl.Next or FlowControl.Return)))
                {
                    throw new InvalidOperationException("Native fluid staging no longer consists of uninterrupted field updates.");
                }
            }
        }

        private static int AuditStateRead(IReadOnlyList<CodeInstruction> code, OpCode cast)
        {
            var reads = code.Select((instruction, index) => (instruction, index)).Where(entry =>
                entry.instruction.opcode == OpCodes.Ldfld && Equals(entry.instruction.operand, _state)).Select(entry => entry.index).ToArray();
            if (reads.Length != 1 || reads[0] + 1 >= code.Count || code[reads[0] + 1].opcode != cast ||
                !Equals(code[reads[0] + 1].operand, typeof(IStatefulPartWithFluidContainer)))
            {
                throw new InvalidOperationException("The native fluid container state read has changed.");
            }
            return reads[0];
        }

        private static int VerifyCommit(IReadOnlyList<CodeInstruction> code)
        {
            var change = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(IStatefulPartWithFluidContainer),
                nameof(IStatefulPartWithFluidContainer.WithFluid), typeof(IStatefulPartWithFluidContainer), typeof(uint), typeof(float), typeof(float)));
            var update = PatchTargets.UniqueCall(code, _updatePart);
            if (change >= update)
            {
                throw new InvalidOperationException("The native fluid container commits before staging its new contents.");
            }
            return update;
        }

        private static IEnumerable<CodeInstruction> CacheState(IEnumerable<CodeInstruction> instructions) => RewriteState(instructions, OpCodes.Isinst);
        private static IEnumerable<CodeInstruction> ContainerState(IEnumerable<CodeInstruction> instructions) => RewriteState(instructions, OpCodes.Castclass);

        private static List<CodeInstruction> RewriteState(IEnumerable<CodeInstruction> instructions, OpCode cast)
        {
            var code = instructions.ToList();
            var read = code[AuditStateRead(code, cast)];
            read.opcode = OpCodes.Call;
            read.operand = AccessTools.DeclaredMethod(typeof(NativeFluidAdapter), nameof(NativeFluidAdapter.Resolve));
            return code;
        }

        private static IEnumerable<CodeInstruction> ContainerCommit(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var update = code[VerifyCommit(code)];
            update.opcode = OpCodes.Call;
            update.operand = AccessTools.DeclaredMethod(typeof(FluidPatches), nameof(CommitState));
            return code;
        }

        private static void CommitState(IShipStateWrite ship, ushort slot, IStatefulPartState state)
        {
            if (state is NativeFluidAdapter.Tank managed)
            {
                if (ship.TryGetStatefulPart(slot, out var current) && ReferenceEquals(NativeFluidAdapter.Resolve(current), managed))
                {
                    managed.Commit();
                }
            }
            else
            {
                ship.UpdatePartState(slot, state);
            }
        }

        private static void PrepareRequests(FluidsServerTracker __instance, float __0)
        {
            var game = GameBootstrap.Current;
            if (game is not { WorldFailurePending: false, World: { Authority: true } world } || world.Resources.Fluid is not { } fluid)
            {
                return;
            }
            try
            {
                world.Resources.RefreshTopology();
                world.Resources.BeginFluidStep(__instance);
                fluid.Request(__instance, __0);
            }
            catch (Exception error)
            {
                game.FailWorld($"StellarWorks fluid requests failed: {error}");
            }
        }

        private static void StageTransfers(FluidsServerTracker __instance, float __0, out NativeFluidAdapter? __state)
        {
            __state = null;
            var game = GameBootstrap.Current;
            if (game is not { WorldFailurePending: false, World: { Authority: true } world } || world.Resources.Fluid is not { } fluid)
            {
                return;
            }
            try
            {
                if (!fluid.StageTransfers(__instance, __0))
                {
                    return;
                }
                __state = fluid;
                world.Resources.BeforeFluidBalance(world, __instance, __0);
            }
            catch (Exception error)
            {
                game.FailWorld($"StellarWorks fluid transfer failed: {error}");
            }
        }

        private static void Balanced(NativeFluidAdapter? __state, Dictionary<uint, FluidGroupServerState> ____fluidGroupStates, bool __runOriginal)
        {
            if (__state == null)
            {
                return;
            }
            if (!__runOriginal)
            {
                GameBootstrap.Current?.FailWorld("Another patch skipped native fluid settlement after accepting StellarWorks transfers.");
                return;
            }
            try
            {
                __state.Finish(____fluidGroupStates);
            }
            catch (Exception error)
            {
                GameBootstrap.Current?.FailWorld($"StellarWorks fluid settlement failed: {error}");
            }
        }
    }
}
