using System.Reflection;
using Players.Interface.Model;
using Ships;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.StateTypes;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using UnityEngine;
using NativeInteraction = Ships.Parts.Common.PartInteraction;

namespace StellarWorks.Game.Internal
{
    internal sealed class NativePartStorage : NativeInventory
    {
        private static FieldInfo _interactions = null!;
        private static FieldInfo _isActive = null!;
        private readonly PartView _owner;
        private readonly StatefulPart _native;
        private readonly Func<TrackedShipServer?> _ship;
        private IStoragePart? _pending;

        internal NativePartStorage(WorldView world, GameplayServices gameplay, NativeContent content,
            PartView owner, StatefulPart native, Func<TrackedShipServer?> ship) : base(world, gameplay, content) =>
            (_owner, _native, _ship) = (owner, native, ship);

        internal new static void Describe(PatchPlan _)
        {
            _interactions = PatchTargets.Field(typeof(NativeInteraction), "interactions", typeof(List<PartInteractionConfig>));
            _isActive = PatchTargets.Field(typeof(NativeInteraction), "isActive", typeof(bool));
            PatchTargets.Method(typeof(IStoragePart), nameof(IStoragePart.WithUpdatedSlot),
                typeof(IStoragePart), typeof(byte), typeof(Items.Model.InventorySlot));
        }

        internal static void ConfigureTarget(GameObject target)
        {
            var interaction = target.AddComponent<NativeInteraction>();
            _interactions.SetValue(interaction, new List<PartInteractionConfig> { new() { type = InteractionType.Interact } });
            _isActive.SetValue(interaction, true);
        }

        private IStoragePart State => _pending ?? (IStoragePart)_native.State;
        public override IGameEntity Owner => _owner;
        public override bool IsValid => _owner.IsValid && _native.State is IStoragePart &&
            _ship() is { } ship && ship.TryGetStatefulPart(_native.Id, out var part) && ReferenceEquals(part, _native);
        protected override int Capacity => State.SlotCount;
        protected override InventorySlot ReadSlot(int index) => Decode(index, State.GetSlot(checked((byte)index)));
        protected override void WriteSlot(InventorySlot slot) =>
            _pending = State.WithUpdatedSlot(checked((byte)slot.Index), Encode(slot));

        protected override void Change(StellarWorks.API.ContentId item, int quantity)
        {
            _pending = State;
            try
            {
                base.Change(item, quantity);
                Commit();
            }
            finally
            {
                _pending = null;
            }
        }

        protected override void Restore(InventorySlot[] snapshot)
        {
            _pending = State;
            try
            {
                base.Restore(snapshot);
                Commit();
            }
            finally
            {
                _pending = null;
            }
        }

        private void Commit()
        {
            if (!IsValid || _ship() is not { } ship)
            {
                throw new InvalidOperationException("Native part inventory has expired.");
            }
            if (!ReferenceEquals(_native.State, _pending))
            {
                ship.UpdatePartState(_native.Id, _pending!);
            }
        }
    }
}
