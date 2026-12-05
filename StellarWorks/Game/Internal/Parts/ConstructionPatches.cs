using System.Reflection.Emit;
using FishNet.Connection;
using HarmonyLib;
using Items.Model;
using Managers.Interface.Model;
using Managers.Server.Services;
using Players;
using Players.Services;
using Research;
using Ships;
using Ships.Interface.Model.Placement;
using Ships.Interface.Settings;
using Ships.Services;
using StellarWorks.Parts;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal static class ConstructionPatches
    {
        internal static void Describe(PatchPlan plan)
        {
            var method = PatchTargets.Generated(typeof(ShipInteractionService), "RpcLogic___PlaceFloatingPart_ServerRPC___",
                typeof(void), typeof(PlaceFloatingPartNetworkRequest), typeof(NetworkConnection));
            var locals = method.GetMethodBody()?.LocalVariables;
            if (locals == null || locals.Count < 3 || locals[0].LocalType != typeof(TrackedPlayerServer) ||
                locals[1].LocalType != typeof(PartSettings) || locals[2].LocalType != typeof(TrackedShipServer))
            {
                throw new InvalidOperationException("The native floating build path no longer holds the audited player, settings and ship locals.");
            }
            Verify(PatchTargets.OriginalCode(method));
            plan.Add(method, typeof(ConstructionPatches), transpiler: nameof(BuildPipeline));
        }

        private static (int Guard, int Add) Verify(IReadOnlyList<CodeInstruction> code)
        {
            var collision = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TrackedShipServer), "IsFloatingPartPlacementFree", typeof(bool),
                typeof(FloatingPartPlacement), typeof(Bounds), typeof(Ships.Interface.Model.Parts.PartContext?)));
            var player = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(PlayersServerTracker),
                nameof(PlayersServerTracker.GetTrackedPlayerFromConnectionId), typeof(TrackedPlayerServer), typeof(int)));
            var settings = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(Ships.Interface.Services.PartSettingsProvider),
                "GetPartSettingById", typeof(PartSettings), typeof(ushort)));
            var ship = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(ShipsServerTracker),
                nameof(ShipsServerTracker.GetShip), typeof(TrackedShipServer), typeof(uint)));
            var free = PatchTargets.UniqueCall(code, PatchTargets.Getter(typeof(TrackedPlayer), nameof(TrackedPlayer.IsUsingCheatFreeBuild), typeof(bool)));
            var cost = PatchTargets.UniqueCall(code, PatchTargets.Getter(typeof(PartSettings), nameof(PartSettings.BuildingCost), typeof(List<ItemDrop>)));
            var afford = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TrackedPlayerServer), nameof(TrackedPlayerServer.HasItemsInInventory),
                typeof(bool), typeof(IEnumerable<ItemDrop>)));
            var deduct = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TrackedPlayerServer), nameof(TrackedPlayerServer.RemoveItemsFromInventory),
                typeof(void), typeof(IEnumerable<ItemDrop>)));
            var add = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TrackedShipServer), nameof(TrackedShipServer.AddStatefulPart),
                typeof(ushort), typeof(PartSettings), typeof(IPartPlacement)));

            if (player + 1 >= settings || settings + 1 >= ship || ship + 1 >= collision ||
                code[player + 1].opcode != OpCodes.Stloc_0 || code[settings + 1].opcode != OpCodes.Stloc_1 ||
                code[ship + 1].opcode != OpCodes.Stloc_2 || free != collision + 4 ||
                (code[collision + 1].opcode != OpCodes.Brtrue && code[collision + 1].opcode != OpCodes.Brtrue_S) ||
                code[collision + 1].operand is not Label go || code[collision + 2].opcode != OpCodes.Ret ||
                !PatchTargets.HasLabel(code[free - 1], go) || code[free - 1].opcode != OpCodes.Ldloc_0 ||
                !(free < cost && cost < afford && afford < deduct && deduct < add) ||
                code[collision + 1].blocks.Count != 0 || code[add].blocks.Count != 0)
            {
                throw new InvalidOperationException("The native floating build path changed before the cost and insertion calls.");
            }

            foreach (var instruction in code.Take(collision))
            {
                if (instruction.operand is Label destination &&
                    code.Skip(collision + 1).Take(add - collision).Any(target => PatchTargets.HasLabel(target, destination)))
                {
                    throw new InvalidOperationException("A native branch bypasses the floating build policy.");
                }
            }
            return (collision + 1, add);
        }

        private static IEnumerable<CodeInstruction> BuildPipeline(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var (guard, add) = Verify(code);
            var build = AccessTools.DeclaredMethod(typeof(ConstructionPatches), nameof(Build));
            var authorize = AccessTools.DeclaredMethod(typeof(ConstructionPatches), nameof(Authorize));
            code.Insert(add, new CodeInstruction(OpCodes.Ldloc_0).MoveLabelsFrom(code[add]));
            code[add + 1].opcode = OpCodes.Call;
            code[add + 1].operand = build;
            code.InsertRange(guard, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldloc_0), new CodeInstruction(OpCodes.Ldloc_1),
                new CodeInstruction(OpCodes.Ldloc_2), new CodeInstruction(OpCodes.Call, authorize)
            });
            return code;
        }

        private static bool Authorize(bool placementFree, PlaceFloatingPartNetworkRequest request, TrackedPlayerServer player, PartSettings settings,
            TrackedShipServer ship)
        {
            if (!placementFree)
            {
                return false;
            }
            if (GameBootstrap.Current is not { } game)
            {
                return true;
            }
            if (game.World is not { } world || !world.View.CanMutate)
            {
                return false;
            }
            var reason = default(string);
            if (game.Factory.TryGet(settings, out var native))
            {
                if (native.Research.Length != 0)
                {
                    var research = UnityEngine.Object.FindFirstObjectByType<ResearchNetworkedState>();
                    if (research == null || native.Research.Any(item => !research.IsResearched(item.id)))
                    {
                        reason = "Required research is locked.";
                    }
                }
                if (reason == null && native.Definition.Surface == PlacementSurface.Jigsaw &&
                    !NativeJigsawPlacement.Authorize(game.Factory, native, ship, request.Placement))
                {
                    reason = "Jigsaw placement requires a matching open point.";
                }
            }
            return world.AuthorizePlacement(request.Placement, player, settings, ship, reason);
        }

        private static ushort Build(TrackedShipServer ship, PartSettings settings, IPartPlacement placement, TrackedPlayerServer player)
        {
            if (GameBootstrap.Current?.World is not { } world)
            {
                return ship.AddStatefulPart(settings, placement);
            }
            var previous = world.Builder;
            world.Builder = world.FindPlayer(player);
            try
            {
                return ship.AddStatefulPart(settings, placement);
            }
            finally
            {
                world.Builder = previous;
            }
        }
    }
}
