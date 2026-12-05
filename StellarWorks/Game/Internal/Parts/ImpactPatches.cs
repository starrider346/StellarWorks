using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Ships;
using Ships.Interface.Model.Joints;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.State;
using Ships.Interface.Settings;
using Ships.Physics;
using Ships.Physics.Collision;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal static class ImpactPatches
    {
        internal static void DescribeResistance(PatchPlan plan)
        {
            var type = typeof(ShipCollisionDestruction);
            var target = PatchTargets.Method(type, "FetchShipDestroyCandidates", typeof(void),
                typeof(RootRelativeShipData), typeof(Vector3), typeof(float));
            FindInsertion(PatchTargets.OriginalCode(target));

            var contact = PatchTargets.Method(type, "ProcessCollisionContact", typeof(void), typeof(ContactPoint), typeof(float));
            var code = PatchTargets.OriginalCode(contact);
            var mass = PatchTargets.UniqueCall(code, PatchTargets.Getter(typeof(ShipRigidbody), "Mass", typeof(float)));
            var destroy = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(IShipStateWrite), "DestroyStatefulPart", typeof(void), typeof(ushort)));
            if (mass < 3 || mass + 1 >= destroy || !UsesField(code[mass - 3], OpCodes.Ldfld, CandidateField("Hardness", typeof(float))) ||
                code[mass + 1].opcode != OpCodes.Mul)
            {
                throw new InvalidOperationException("Expected native collision resistance multiplied by rigidbody mass before part destruction.");
            }

            plan.Add(target, typeof(ImpactPatches), transpiler: nameof(OverrideCandidateResistance));
        }

        internal static void DescribeDestruction(PatchPlan plan)
        {
            var ship = typeof(TrackedShipServer);
            var destroy = PatchTargets.Method(ship, nameof(TrackedShipServer.DestroyStatefulPart), typeof(void), typeof(ushort));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(destroy), PatchTargets.Method(ship, "RemoveStatefulPart", typeof(void), typeof(StatefulPart)));
            plan.Add(destroy, typeof(ImpactPatches), prefix: nameof(CaptureDestroyedPart), postfix: nameof(RecordDestruction));
        }

        private static IEnumerable<CodeInstruction> OverrideCandidateResistance(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var (insert, part) = FindInsertion(code);
            var resolve = PatchTargets.Method(typeof(ImpactPatches), nameof(ResolveResistance), typeof(float), typeof(float), typeof(StatefulPart));
            code.InsertRange(insert, new[] { new CodeInstruction(part.opcode, part.operand), new CodeInstruction(OpCodes.Call, resolve) });
            return code;
        }

        private static (int Insert, CodeInstruction Part) FindInsertion(IReadOnlyList<CodeInstruction> code)
        {
            var type = typeof(ShipCollisionDestruction);
            var stock = PatchTargets.Field(type, "StatefulPartHardness", typeof(float)).GetRawConstantValue();
            var settings = PatchTargets.UniqueCall(code, PatchTargets.Getter(typeof(StatefulPart), "Settings", typeof(PartSettings)));
            var partId = UniqueFieldStore(code, CandidateField("StatefulPartId", typeof(ushort)));
            var hardness = UniqueFieldStore(code, CandidateField("Hardness", typeof(float)));
            var constants = Enumerable.Range(settings + 1, partId - settings - 1)
                .Where(index => code[index].opcode == OpCodes.Ldc_R4 && Equals(code[index].operand, stock)).ToArray();
            if (constants.Length == 1)
            {
                var factor = constants[0];
                var part = code[settings - 1];
                if (settings >= 3 && factor >= settings + 12 && factor + 2 < partId && partId + 1 < hardness &&
                    SameLocal(code[settings - 2], OpCodes.Stloc_S, part) &&
                    SameLocal(code[partId - 2], OpCodes.Ldloc_S, part) &&
                    UsesField(code[partId - 1], OpCodes.Ldfld, PatchTargets.Field(typeof(StatefulPart), "Id", typeof(ushort))) &&
                    IsBoundsVolume(code, factor - 11) && code[factor + 1].opcode == OpCodes.Mul &&
                    SameLocal(code[factor + 2], OpCodes.Stloc_S, code[hardness - 1]) &&
                    part.opcode == OpCodes.Ldloc_S && code[hardness - 1].opcode == OpCodes.Ldloc_S)
                {
                    return (factor + 2, part);
                }
            }
            throw new InvalidOperationException("Expected the stock bounds-based resistance assignment for the same stateful part in the native collision candidates.");
        }

        private static bool IsBoundsVolume(IReadOnlyList<CodeInstruction> code, int start)
        {
            var bounds = PatchTargets.Field(typeof(ShipPartBounds), "bounds", typeof(Vector3));
            var load = code[start];
            return load.opcode == OpCodes.Ldloc_S && UsesField(code[start + 1], OpCodes.Ldflda, bounds) &&
                UsesField(code[start + 2], OpCodes.Ldfld, PatchTargets.Field(typeof(Vector3), "x", typeof(float))) &&
                SameLocal(code[start + 3], OpCodes.Ldloc_S, load) && UsesField(code[start + 4], OpCodes.Ldflda, bounds) &&
                UsesField(code[start + 5], OpCodes.Ldfld, PatchTargets.Field(typeof(Vector3), "y", typeof(float))) && code[start + 6].opcode == OpCodes.Mul &&
                SameLocal(code[start + 7], OpCodes.Ldloc_S, load) && UsesField(code[start + 8], OpCodes.Ldflda, bounds) &&
                UsesField(code[start + 9], OpCodes.Ldfld, PatchTargets.Field(typeof(Vector3), "z", typeof(float))) && code[start + 10].opcode == OpCodes.Mul;
        }

        private static FieldInfo CandidateField(string name, Type fieldType) => PatchTargets.Field(
            typeof(ShipCollisionDestruction).GetNestedType("DestroyCandidate", BindingFlags.NonPublic) ??
                throw new InvalidOperationException("The native collision candidate type is missing."), name, fieldType);

        private static int UniqueFieldStore(IReadOnlyList<CodeInstruction> code, FieldInfo field) =>
            Enumerable.Range(0, code.Count).Single(index => UsesField(code[index], OpCodes.Stfld, field));

        private static bool UsesField(CodeInstruction instruction, OpCode opcode, FieldInfo field) =>
            instruction.opcode == opcode && Equals(instruction.operand, field);

        private static bool SameLocal(CodeInstruction instruction, OpCode opcode, CodeInstruction other) =>
            instruction.opcode == opcode && instruction.operand != null && Equals(instruction.operand, other.operand);

        private static float ResolveResistance(float stock, StatefulPart part) =>
            GameBootstrap.Current is { World.Authority: true } game && game.Factory.TryGet(part.Settings, out var custom) &&
            custom.Definition.Resistance is { } resistance ? resistance : stock;

        private static void CaptureDestroyedPart(TrackedShipServer __instance, ushort __0, out StatefulPart? __state)
        {
            __state = null;
            if (GameBootstrap.Current?.World is { Authority: true })
            {
                __instance.State.TryGetPart(__0, out __state);
            }
        }

        private static void RecordDestruction(TrackedShipServer __instance, ushort __0, StatefulPart? __state, bool __runOriginal)
        {
            if (__runOriginal && __state != null && GameBootstrap.Current?.World is { Authority: true } world &&
                (!__instance.State.TryGetPart(__0, out var current) || !ReferenceEquals(current, __state)))
            {
                world.MarkDestroyed(__state);
            }
        }
    }
}
