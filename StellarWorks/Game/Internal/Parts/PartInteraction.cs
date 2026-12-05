using global::Core.Services;
using Players.Interface.Model;
using Players.Services;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.State;
using Ships.Interface.Settings;
using Ships.Parts.Common.Model;
using Ships.Parts.Common.Utils;
using Ships.Physics;
using StellarWorks.Gameplay;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed class PartInteraction : MonoBehaviour, IContextAwarePart, IInteractableObject
    {
        private static readonly PartInteractionConfig[] Actions = { new() { type = InteractionType.Interact } };
        private IShipStateRead? _ship;
        private StatefulPart? _source;
        private PartAddress _address;
        private PartSettings? _settings;

        internal static void Describe(PatchPlan _)
        {
            var add = PatchTargets.Method(typeof(ShipInteractionColliders), nameof(ShipInteractionColliders.AddStatefulPart),
                typeof(void), typeof(StatefulPart));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(add), PatchTargets.Method(typeof(IContextAwarePart),
                nameof(IContextAwarePart.SetContext), typeof(void), typeof(ShipPartContext)));
            PatchTargets.Method(typeof(IShipStateRead), nameof(IShipStateRead.TryGetStatefulPart),
                typeof(bool), typeof(ushort), typeof(StatefulPart).MakeByRefType());
        }

        public bool IsActive => Resolve(GameBootstrap.Current?.World) != null;
        public float DetectionDistance => 2.5f;
        public IReadOnlyCollection<PartInteractionConfig> Interactions => Actions;

        public void SetContext(ShipPartContext context)
        {
            _address = new PartAddress(context.Part.ShipId, context.Part.PartId);
            _settings = context.Settings;
            _ship = context.ShipStateRead;
            _source = null;
            _ship?.TryGetStatefulPart(_address.Part, out _source);
        }

        public bool Interact(InteractionType type)
        {
            var world = GameBootstrap.Current?.World;
            if (type != InteractionType.Interact || world == null || Resolve(world) is not { } part)
            {
                return false;
            }

            var local = ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer;
            var player = local == null ? null :
                world.Authority ? world.FindPlayerByConnection(local.ConnectionId) : world.FindPlayer(local);
            world.Gameplay.PartInteracted.Publish(new PartInteractedEvent(world.View, part, player));
            return true;
        }

        public void EnableHover() { }
        public void DisableHover() { }

        private IPart? Resolve(NativeWorld? world)
        {
            if (!isActiveAndEnabled || world is not { Gameplay.PartInteracted.Any: true } ||
                _settings == null || _source == null || _ship == null ||
                !_ship.TryGetStatefulPart(_address.Part, out var current) || !ReferenceEquals(current, _source))
            {
                return null;
            }
            return world.FindLocalInteraction(_address, _settings) is { IsValid: true, Custom.IsActive: true } part
                ? part : null;
        }
    }
}
