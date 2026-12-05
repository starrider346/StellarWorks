using Items.Model;
using Players;
using Players.Network;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using InventorySlot = StellarWorks.Industry.InventorySlot;
using NativeSlot = Items.Model.InventorySlot;

namespace StellarWorks.Game.Internal
{
    internal abstract class NativeInventory : SlotInventory
    {
        private readonly NativeContent _content;
        protected NativeInventory(WorldView world, GameplayServices gameplay, NativeContent content) : base(world, gameplay) =>
            _content = content;

        private static Func<TrackedPlayer, PlayerNetworkState>? _readPlayerState;

        internal static void Describe(PatchPlan _)
        {
            var getter = PatchTargets.Getter(typeof(TrackedPlayer), "NetworkState", typeof(PlayerNetworkState));
            PatchTargets.Getter(typeof(PlayerNetworkState), nameof(PlayerNetworkState.Inventory), typeof(IReadOnlyList<NativeSlot>));
            PatchTargets.Getter(typeof(PlayerNetworkState), nameof(PlayerNetworkState.Toolbar), typeof(IReadOnlyList<NativeSlot>));
            PatchTargets.Method(typeof(TrackedPlayerServer), nameof(TrackedPlayerServer.AddItemToInventory), typeof(void), typeof(ItemDrop));
            PatchTargets.Method(typeof(TrackedPlayerServer), nameof(TrackedPlayerServer.RemoveItemsFromInventory), typeof(void), typeof(IEnumerable<ItemDrop>));
            PatchTargets.Method(typeof(PlayerNetworkState), nameof(PlayerNetworkState.ServerSetInventorySlot), typeof(void), typeof(byte), typeof(NativeSlot));
            PatchTargets.Method(typeof(PlayerNetworkState), nameof(PlayerNetworkState.ServerSetToolbarSlot), typeof(void), typeof(byte), typeof(NativeSlot));
            _readPlayerState = (Func<TrackedPlayer, PlayerNetworkState>)getter.CreateDelegate(typeof(Func<TrackedPlayer, PlayerNetworkState>));
        }

        internal static IInventory? ForPlayer(WorldView world, GameplayServices gameplay, NativeContent content,
            PlayerView view, TrackedPlayer player)
        {
            if (_readPlayerState is not { } readPlayerState ||
                player is not TrackedPlayerServer && player is not TrackedPlayerLocalClient)
            {
                return null;
            }
            var state = readPlayerState(player);
            return state == null ? null : new NativePlayerInventory(world, gameplay, content, view, state, player as TrackedPlayerServer);
        }

        protected override int StackLimit(ContentId item) => _content.SolidStackLimit(item);
        protected uint NativeNumber(ContentId id) => _content.Mappings.Number(RegistryKind.Item, id);

        protected InventorySlot Decode(int index, NativeSlot slot) => !slot.HasItem ? new(index, null, 0) :
            new(index, _content.Mappings.Identity(RegistryKind.Item, slot.ItemId), slot.Quantity);

        protected NativeSlot Encode(InventorySlot slot) => slot.Item is { } item
            ? new NativeSlot { HasItem = true, ItemId = NativeNumber(item), Quantity = checked((byte)slot.Quantity) }
            : default;

        protected override void ReportRollbackFailure(Exception error)
        {
            base.ReportRollbackFailure(error);
            GameBootstrap.Current?.FailWorld("A native inventory could not be restored after a failed operation. The world was stopped before saving.");
        }

        private sealed class NativePlayerInventory : NativeInventory
        {
            private readonly PlayerView _owner;
            private readonly PlayerNetworkState _state;
            private readonly TrackedPlayerServer? _authority;

            internal NativePlayerInventory(WorldView world, GameplayServices gameplay, NativeContent content, PlayerView owner,
                PlayerNetworkState state, TrackedPlayerServer? authority) : base(world, gameplay, content) =>
                (_owner, _state, _authority) = (owner, state, authority);

            public override IGameEntity Owner => _owner;
            public override bool IsValid => _owner.IsValid && _state != null;
            protected override int Capacity => _state.Toolbar.Count + _state.Inventory.Count;

            protected override InventorySlot ReadSlot(int index)
            {
                var toolbar = _state.Toolbar;
                return Decode(index, index < toolbar.Count ? toolbar[index] : _state.Inventory[index - toolbar.Count]);
            }

            protected override void Change(ContentId item, int quantity)
            {
                if (_authority == null)
                {
                    throw new InvalidOperationException("Player inventory mutation requires authority.");
                }
                var number = NativeNumber(item);
                var remaining = Math.Abs(quantity);
                while (remaining != 0)
                {
                    var amount = (byte)Math.Min(byte.MaxValue, remaining);
                    var drop = new ItemDrop { ItemId = number, Quantity = amount };
                    if (quantity > 0)
                    {
                        _authority.AddItemToInventory(drop);
                    }
                    else
                    {
                        _authority.RemoveItemsFromInventory(new[] { drop });
                    }
                    remaining -= amount;
                }
            }

            protected override void WriteSlot(InventorySlot slot)
            {
                var value = Encode(slot);
                var toolbar = _state.Toolbar.Count;
                if (slot.Index < toolbar)
                {
                    _state.ServerSetToolbarSlot((byte)slot.Index, value);
                }
                else
                {
                    _state.ServerSetInventorySlot((byte)(slot.Index - toolbar), value);
                }
            }
        }
    }

}
