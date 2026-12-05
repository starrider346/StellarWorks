using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Ships.Cables;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Model.Parts.StateTypes;

namespace StellarWorks.Game.Internal.Resources
{
    internal static class SignalPatches
    {
        private static AccessTools.FieldRef<ConnectionsTracker, ConnectionGroupMap> _map = null!;
        private static FieldInfo _partState = null!;

        internal static ConnectionGroupMap? SignalGroups(ConnectionsTracker tracker) => _map(tracker);

        internal static void Describe(PatchPlan plan)
        {
            _map = AccessTools.FieldRefAccess<ConnectionsTracker, ConnectionGroupMap>(
                PatchTargets.Field(typeof(ConnectionsTracker), "SignalGroupMap", typeof(ConnectionGroupMap)));
            _partState = PatchTargets.Field(typeof(StatefulPart), nameof(StatefulPart.State), typeof(IStatefulPartState));
            var solver = typeof(SignalConnectionsServerUpdater);
            PatchTargets.Field(solver, "_connections", typeof(ConnectionsServerTracker));
            var update = PatchTargets.Method(solver, nameof(SignalConnectionsServerUpdater.UpdateSignalValues), typeof(void), typeof(float));
            var graph = PatchTargets.Method(solver, "BuildOperationsStackCache", typeof(void));
            var evaluate = PatchTargets.Method(solver, "ExecuteOperations", typeof(void), typeof(float));
            var clock = PatchTargets.OriginalCode(update);
            if (PatchTargets.UniqueCall(clock, graph) >= PatchTargets.UniqueCall(clock, evaluate))
            {
                throw new InvalidOperationException("The native signal graph is no longer prepared before its evaluation.");
            }
            var generated = solver.GetNestedType("<>c", BindingFlags.NonPublic) ?? throw new MissingMemberException(solver.FullName, "<>c");
            var emitterFilter = PatchTargets.Generated(generated, "<BuildOperationsStackCache>b__", typeof(bool), typeof(StatefulPart));
            var values = typeof(SignalConnectionGroupValues);
            var sockets = PatchTargets.Method(values, "TryAddSocket", typeof(void), typeof(EntityPartSocket),
                typeof(List<EntityPartSocket>), typeof(List<EntityPartSocket>));
            var read = PatchTargets.Method(values, "GetSocketSignal", typeof(double), typeof(EntityPartSocket));
            var merge = PatchTargets.Method(values, nameof(SignalConnectionGroupValues.UpdateGroupSignalValue), typeof(void), typeof(uint));
            var mergeCode = PatchTargets.OriginalCode(merge);
            var source = PatchTargets.UniqueCall(mergeCode, read);
            var conflict = PatchTargets.UniqueCall(mergeCode, PatchTargets.Method(typeof(SignalCablesUtils), nameof(SignalCablesUtils.ResolveConflictingSignal),
                typeof(double), typeof(double), typeof(double)));
            if (source >= conflict)
            {
                throw new InvalidOperationException("The native signal solver no longer resolves sources using the verified order.");
            }

            ValidateRead(PatchTargets.OriginalCode(graph), OpCodes.Castclass);
            ValidateRead(PatchTargets.OriginalCode(emitterFilter), OpCodes.Isinst);
            ValidateRead(PatchTargets.OriginalCode(sockets), OpCodes.Isinst);

            var owner = typeof(SignalPatches);
            plan.Add(graph, owner, transpiler: nameof(RootState));
            plan.Add(emitterFilter, owner, transpiler: nameof(EmitterTest));
            plan.Add(sockets, owner, transpiler: nameof(EmitterTest));
            plan.Add(read, owner, prefix: nameof(OutputValue));
            plan.Add(update, owner, postfix: nameof(SampleInputs));
        }

        private static int ValidateRead(IReadOnlyList<CodeInstruction> code, OpCode cast)
        {
            var action = -1;
            for (var index = 0; index + 1 < code.Count; index++)
            {
                if (code[index].opcode != OpCodes.Ldfld || !Equals(code[index].operand, _partState) ||
                    code[index + 1].opcode != cast || !Equals(code[index + 1].operand, typeof(ISignalEmitterState)))
                {
                    continue;
                }
                if (action >= 0)
                {
                    throw new InvalidOperationException("Multiple native signal emitter state reads matched the hook.");
                }
                action = index;
            }
            return action >= 0 ? action : throw new InvalidOperationException("The native signal emitter state read has changed.");
        }

        private static IEnumerable<CodeInstruction> RootState(IEnumerable<CodeInstruction> instructions) => Rewrite(instructions, OpCodes.Castclass);
        private static IEnumerable<CodeInstruction> EmitterTest(IEnumerable<CodeInstruction> instructions) => Rewrite(instructions, OpCodes.Isinst);

        private static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, OpCode cast)
        {
            var code = instructions.ToList();
            var read = code[ValidateRead(code, cast)];
            read.opcode = OpCodes.Call;
            read.operand = AccessTools.DeclaredMethod(typeof(SignalPatches), nameof(ResolveEmitter));
            return code;
        }

        private static IStatefulPartState ResolveEmitter(StatefulPart part) =>
            part.Settings.id >= 10001 && GameBootstrap.Current?.World?.Resources.Signal is { } signal ? signal.EmitterState(part) : part.State;

        private static bool OutputValue(EntityPartSocket __0, ref double __result)
        {
            if (GameBootstrap.Current?.World?.Resources.Signal is not { } signal || !signal.TryOutput(__0, out var output))
            {
                return true;
            }
            __result = output;
            return false;
        }

        private static void SampleInputs(ConnectionsServerTracker ____connections, bool __runOriginal)
        {
            var game = GameBootstrap.Current;
            if (!__runOriginal || game is not { WorldFailurePending: false, World: { Authority: true } world } ||
                world.Resources.Signal is not { } signal)
            {
                return;
            }
            try
            {
                world.Resources.RefreshTopology();
                signal.Sample(____connections);
            }
            catch (Exception error)
            {
                game.FailWorld($"StellarWorks signal observation failed: {error}");
            }
        }
    }
}
