using System.Reflection.Emit;
using HarmonyLib;
using Players;
using Players.Interface.Values;
using Players.Network;
using UnityEngine;

namespace StellarWorks.Game.Internal.UI
{
    internal static class GodModePatches
    {
        internal static void Describe(PatchPlan plan)
        {
            var updater = typeof(PlayerStatusUpdater);
            var collision = PatchTargets.Method(updater, nameof(PlayerStatusUpdater.OnCollisionDamage), typeof(void), typeof(float));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(collision), PatchTargets.Method(updater, "TakeDamage", typeof(void), typeof(float)));
            plan.Add(collision, typeof(GodModePatches), prefix: nameof(AllowCollisionDamage));

            var status = PatchTargets.Method(updater, nameof(PlayerStatusUpdater.UpdateStatus), typeof(void), typeof(float));
            OxygenSupplyCall(PatchTargets.OriginalCode(status));
            plan.Add(status, typeof(GodModePatches), transpiler: nameof(PreserveOxygen));
        }

        private static bool AllowCollisionDamage(PlayerNetworkState ____state) => !Protected(____state);

        private static bool Protected(PlayerNetworkState state) =>
            GameBootstrap.Current?.ConsoleCommands?.Protects(state) == true;

        private static float KeepOxygenSupply(float supplied, float consumption, PlayerNetworkState state) =>
            Protected(state) ? Mathf.Max(supplied, consumption) : supplied;

        private static IEnumerable<CodeInstruction> PreserveOxygen(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var supply = OxygenSupplyCall(code);
            var player = PatchTargets.Field(typeof(PlayerStatusUpdater), "_state", typeof(PlayerNetworkState));
            var keep = PatchTargets.Method(typeof(GodModePatches), nameof(KeepOxygenSupply), typeof(float),
                typeof(float), typeof(float), typeof(PlayerNetworkState));
            code.InsertRange(supply + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldloc_0),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, player),
                new CodeInstruction(OpCodes.Call, keep)
            });
            return code;
        }

        private static int OxygenSupplyCall(IReadOnlyList<CodeInstruction> code)
        {
            var rate = PatchTargets.Field(typeof(PlayerStatusSettings), nameof(PlayerStatusSettings.oxygenConsumptionRate), typeof(float));
            var supply = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(PlayerStatusUpdater), "TryTakeOxygen", typeof(float), typeof(float)));
            var loads = code.Select((instruction, index) => (instruction, index))
                .Where(entry => entry.instruction.opcode == OpCodes.Ldfld && Equals(entry.instruction.operand, rate)).ToArray();
            if (loads.Length != 1 || loads[0].index + 3 >= supply || supply + 3 >= code.Count)
            {
                throw new InvalidOperationException("The native oxygen consumption calculation changed.");
            }
            var load = loads[0].index;
            if (code[load + 1].opcode != OpCodes.Ldarg_1 || code[load + 2].opcode != OpCodes.Mul ||
                code[load + 3].opcode != OpCodes.Stloc_0 || code[supply + 1].opcode != OpCodes.Stloc_S ||
                code[supply + 2].opcode != OpCodes.Ldloc_S || code[supply + 3].opcode != OpCodes.Ldloc_0 ||
                !Equals(code[supply + 1].operand, code[supply + 2].operand))
            {
                throw new InvalidOperationException("The native oxygen supply is no longer compared with the expected consumption.");
            }
            return supply;
        }
    }
}
