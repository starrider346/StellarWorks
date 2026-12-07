using System.Reflection;
using global::Core.Services;
using global::Core.Utils;
using Managers.Interface.Services;
using Managers.Server.Services;
using Players;
using Players.Interface.Model;
using Players.Values;
using Ships;
using Ships.Interface.Model.Parts;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using UnityEngine;
using WorldTracking.Interface.Services;
using NativePartInteraction = Ships.Parts.Common.PartInteraction;
using PartInteractNetworkRequest = Managers.Interface.Model.PartInteractNetworkRequest;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NativeWorld
    {
        private static FieldInfo _craftingPlayerProperties = null!;
        private static Func<TrackedPlayerLocalClient, uint, CameraPhysicsData> _craftingCamera = null!;
        private const float CraftingReachSquared = PartInteraction.Reach * PartInteraction.Reach;

        internal static void DescribeCrafting(PatchPlan plan)
        {
            _craftingPlayerProperties = PatchTargets.Field(typeof(TrackedPlayerServer), "_properties", typeof(PlayerProperties));
            var camera = PatchTargets.Method(typeof(TrackedPlayerLocalClient), "CalculateCameraPhysics", typeof(CameraPhysicsData), typeof(uint));
            _craftingCamera = (Func<TrackedPlayerLocalClient, uint, CameraPhysicsData>)camera.CreateDelegate(
                typeof(Func<TrackedPlayerLocalClient, uint, CameraPhysicsData>));

            var interact = PatchTargets.Method(typeof(NativePartInteraction), nameof(NativePartInteraction.Interact),
                typeof(bool), typeof(InteractionType));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(interact), PatchTargets.Method(typeof(IShipInteractionNetworkService),
                nameof(IShipInteractionNetworkService.StartInteractWithPart), typeof(void), typeof(PartInteractNetworkRequest)));
            plan.Add(PatchTargets.Method(typeof(ShipInteractionService), nameof(ShipInteractionService.StartInteractWithPart),
                typeof(void), typeof(PartInteractNetworkRequest)), typeof(NativeWorld), prefix: nameof(StartCraftingInteraction));
        }

        private static bool StartCraftingInteraction(PartInteractNetworkRequest __0)
        {
            var game = GameBootstrap.Current;
            var address = new PartAddress(__0.ShipId, __0.PartId);
            if (game?.World is not { } world || !world._visuals.TryGetValue(address, out var visual) ||
                visual.Native.Definition.Id != BuiltInCrafting.Bench)
            {
                return true;
            }

            if (world.FindLocalInteraction(address, visual.Native.Settings) is { IsValid: true, Custom.IsActive: true } bench)
            {
                var interaction = world.CreateInteractionEvent(bench, out var local);
                if (local != null && interaction.Player is { } player)
                {
                    game.Crafting?.TryOpen(world, bench, player, local);
                }
                world.Gameplay.PartInteracted.Publish(interaction);
            }
            return false;
        }

        internal bool CanUseCraftingBench(IPart bench, TrackedPlayerLocalClient player)
        {
            if (View.State != WorldState.Loaded || !CanUseBench(player.State.Type) ||
                bench.Custom?.NativeAddress is not { } location)
            {
                return false;
            }
            var address = new PartAddress(location.ShipId, location.PartId);
            if (!_visuals.TryGetValue(address, out var visual) || visual.Native.CraftingInteractionBounds is not { } bounds ||
                !ReferenceEquals(FindLocalInteraction(address, visual.Native.Settings), bench))
            {
                return false;
            }
            TrackedShip? ship = Authority ? _ships.GetValueOrDefault(address.Ship) : _clientShips.GetValueOrDefault(address.Ship);
            return ship is { IsShipDestroyed: false } && ship.TryGetStatefulPart(address.Part, out var native) &&
                WithinReach(_craftingCamera(player, ship.RelativeSpaceId).CameraPos, native, bounds);
        }

        internal InventoryFailure TryCraft(int connectionId, PartAddress address, Guid benchId, ContentId recipeId)
        {
            if (!View.CanMutate || !_playerConnections.TryGetValue(connectionId, out var player) ||
                player.ConnectionId != connectionId || !CanUseBench(player.State.Type))
            {
                return InventoryFailure.Unavailable;
            }
            if (!_server.TryGetValue(address, out var binding) || binding.Instance.Id != benchId ||
                !binding.Instance.Active || !BindingLive(binding) || binding.Ship.IsShipDestroyed)
            {
                return InventoryFailure.Unavailable;
            }
            if (!_factory.TryGet(binding.Native.Settings, out var part) || part.CraftingInteractionBounds is not { } bounds ||
                !CanReachBench(player, binding.Ship, binding.Native, bounds))
            {
                return InventoryFailure.Unavailable;
            }

            var content = _factory.Content;
            if (!content.Recipes.TryGetValue(recipeId, out var recipe))
            {
                return InventoryFailure.UnknownItem;
            }
            if (!content.IsRecipeUnlocked(recipeId))
            {
                return InventoryFailure.Unavailable;
            }
            return NativeInventory.Craft(FindPlayer(player)?.Inventory, recipe);
        }

        private static bool CanUseBench(PlayerStateType state) => state is PlayerStateType.Walking or PlayerStateType.CheatFlying;

        private static bool CanReachBench(TrackedPlayerServer player, TrackedShip ship, StatefulPart bench,
            Bounds bounds)
        {
            if (_craftingPlayerProperties.GetValue(player) is not PlayerProperties properties)
            {
                return false;
            }
            var physics = player.PhysicsState;
            var eye = properties.CalculateCameraPosition(physics.Position, physics.Rotation, physics.IsCrouching ? 1f : 0f);
            if (physics.SpaceId != ship.RelativeSpaceId)
            {
                var transpose = ServiceLocator.GetService<IWorldTransposeServer>();
                var spaces = ServiceLocator.GetService<ISpacesServerProvider>();
                if (transpose == null || spaces == null || !spaces.HasSpace(physics.SpaceId) || !spaces.HasSpace(ship.RelativeSpaceId))
                {
                    return false;
                }
                eye = transpose.Position(physics.SpaceId, ship.RelativeSpaceId, eye);
            }
            return WithinReach(eye, bench, bounds);
        }

        private static bool WithinReach(Vector3 eye, StatefulPart bench, Bounds bounds)
        {
            var localEye = Quaternion.Inverse(bench.LocalRotation) * (eye - bench.LocalPosition);
            return (localEye - bounds.ClosestPoint(localEye)).sqrMagnitude <= CraftingReachSquared;
        }
    }
}
