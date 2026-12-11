using System.Reflection.Emit;
using HarmonyLib;
using Items.Model;
using Managers.Client.Services;
using Players.Interface.Model;
using Ships.Cables.VisualObjects;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal static class FluidCableLabelPatches
    {
        internal static void Describe(PatchPlan plan)
        {
            var update = PatchTargets.Method(typeof(CableHighlightUpdater), "UpdateLabel", typeof(void),
                typeof(CableVisual), typeof(ICamera));
            AssetNameRead(PatchTargets.OriginalCode(update));
            plan.Add(update, typeof(FluidCableLabelPatches), transpiler: nameof(UseFluidDisplayName));
        }

        private static IEnumerable<CodeInstruction> UseFluidDisplayName(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var nameRead = code[AssetNameRead(code)];
            nameRead.opcode = OpCodes.Call;
            nameRead.operand = PatchTargets.Method(typeof(FluidCableLabelPatches), nameof(DisplayName), typeof(string), typeof(Object));
            return code;
        }

        private static int AssetNameRead(IReadOnlyList<CodeInstruction> code) =>
            PatchTargets.UniqueCall(code, PatchTargets.Getter(typeof(Object), nameof(Object.name), typeof(string)));

        private static string DisplayName(Object asset) =>
            asset is ItemSettings item && !string.IsNullOrWhiteSpace(item.itemName) ? item.itemName : asset.name;
    }
}
