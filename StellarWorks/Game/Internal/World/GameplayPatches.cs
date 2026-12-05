using Players;
using Players.Services;
using Research;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Services;
using StellarWorks.API;
using StellarWorks.Gameplay;

namespace StellarWorks.Game.Internal
{
    internal static class GameplayPatches
    {
        private static NativeWorld? World => GameBootstrap.Current?.World;

        internal static void DescribeClientObservation(PatchPlan plan)
        {
            var owner = typeof(GameplayPatches);
            plan.Add(PatchTargets.Method(typeof(ShipsClientTracker), nameof(ShipsClientTracker.TrackShip), typeof(void), typeof(ShipState)),
                owner, postfix: nameof(ClientShipTracked));
            plan.Add(PatchTargets.Method(typeof(ShipsClientTracker), nameof(ShipsClientTracker.UntrackShip), typeof(void), typeof(uint)),
                owner, prefix: nameof(CaptureClientShip), postfix: nameof(ClientShipUntracked));
            plan.Add(PatchTargets.Method(typeof(ShipState), nameof(ShipState.AddStatefulPart), typeof(void), typeof(StatefulPart)),
                owner, postfix: nameof(ClientPartAdded));
        }

        internal static void DescribePlayers(PatchPlan plan)
        {
            var owner = typeof(GameplayPatches);
            plan.Add(PatchTargets.Method(typeof(PlayersServerTracker), nameof(PlayersServerTracker.ServerRegisterPlayer), typeof(void),
                typeof(TrackedPlayerServer)), owner, postfix: nameof(ServerPlayerTracked));
            plan.Add(PatchTargets.Method(typeof(PlayersServerTracker), nameof(PlayersServerTracker.ServerUnregisterPlayer), typeof(void),
                typeof(TrackedPlayerServer)), owner, postfix: nameof(ServerPlayerUntracked));
            plan.Add(PatchTargets.Method(typeof(PlayersClientTracker), nameof(PlayersClientTracker.RegisterLocalPlayer), typeof(void),
                typeof(TrackedPlayerLocalClient)), owner, postfix: nameof(ClientLocalTracked));
            plan.Add(PatchTargets.Method(typeof(PlayersClientTracker), nameof(PlayersClientTracker.RegisterOtherPlayer), typeof(void),
                typeof(TrackedPlayerOtherClient)), owner, postfix: nameof(ClientOtherTracked));
            plan.Add(PatchTargets.Method(typeof(PlayersClientTracker), nameof(PlayersClientTracker.UnregisterOtherPlayer), typeof(void),
                typeof(TrackedPlayerOtherClient)), owner, postfix: nameof(ClientOtherUntracked));
        }

        internal static void DescribeResearch(PatchPlan plan) =>
            plan.Add(PatchTargets.Method(typeof(ResearchNetworkedState), nameof(ResearchNetworkedState.ServerMarkResearchAsDone),
                typeof(void), typeof(ushort)), typeof(GameplayPatches), prefix: nameof(ResearchBefore), postfix: nameof(ResearchAfter));

        private static void ClientShipTracked(ShipsClientTracker __instance, ShipState __0)
        {
            if (World is { Authority: false } world && __instance.TryGetTrackedShip(__0.Id, out var ship) && ReferenceEquals(ship.State, __0))
            {
                world.TrackClientShip(ship);
            }
        }

        private static void CaptureClientShip(ShipsClientTracker __instance, uint __0, out TrackedShipClient? __state)
        {
            __state = null;
            if (World is { Authority: false })
            {
                __instance.TryGetTrackedShip(__0, out __state);
            }
        }

        private static void ClientShipUntracked(ShipsClientTracker __instance, uint __0, TrackedShipClient? __state)
        {
            if (__state != null && (!__instance.TryGetTrackedShip(__0, out var current) || !ReferenceEquals(__state, current)))
            {
                World?.UntrackClientShip(__state);
            }
        }

        private static void ClientPartAdded(ShipState __instance, StatefulPart __0)
        {
            if (World is { Authority: false } world && __instance.TryGetPart(__0.Id, out var actual) && ReferenceEquals(actual, __0))
            {
                world.TrackClientPart(__instance, __0);
            }
        }

        private static void ServerPlayerTracked(PlayersServerTracker __instance, TrackedPlayerServer __0)
        {
            if (World is { Authority: true } world && __instance.ActivePlayers.Contains(__0))
            {
                world.TrackPlayer(__0);
            }
        }

        private static void ServerPlayerUntracked(PlayersServerTracker __instance, TrackedPlayerServer __0)
        {
            if (World is { Authority: true } world && !__instance.ActivePlayers.Contains(__0))
            {
                world.UntrackPlayer(__0);
            }
        }

        private static void ClientLocalTracked(PlayersClientTracker __instance, TrackedPlayerLocalClient __0)
        {
            if (World is { Authority: false } world && ReferenceEquals(__instance.LocalPlayer, __0))
            {
                world.TrackClientPlayer(__0, () => __0.Position);
            }
        }

        private static void ClientOtherTracked(TrackedPlayerOtherClient __0)
        {
            if (World is { Authority: false } world)
            {
                world.TrackClientPlayer(__0, () => __0.Position);
            }
        }

        private static void ClientOtherUntracked(TrackedPlayerOtherClient __0)
        {
            if (World is { Authority: false } world)
            {
                world.UntrackPlayer(__0);
            }
        }

        private static void ResearchBefore(ResearchNetworkedState __instance, ushort __0, out bool __state) =>
            __state = World is { Authority: true, View.State: WorldState.Loaded, Gameplay.ResearchUnlocked.Any: true } &&
                __instance.IsServerInitialized && !__instance.IsResearched(__0);

        private static void ResearchAfter(ResearchNetworkedState __instance, ushort __0, bool __state)
        {
            if (__state && World is { Authority: true } world && __instance.IsResearched(__0) &&
                GameBootstrap.Current is { } game)
            {
                world.Gameplay.ResearchUnlocked.Publish(new ResearchUnlockedEvent(world.View, game.Definitions.ResearchIdentity(__0)));
            }
        }

    }
}
