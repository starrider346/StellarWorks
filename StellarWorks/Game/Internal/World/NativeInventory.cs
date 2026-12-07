using Items.Model;
using Players;
using Players.Network;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using StellarWorks.Parts;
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

        internal static InventoryFailure CheckCraft(IInventory inventory, RecipeDefinition recipe, IReadOnlyList<InventorySlot> slots) =>
            inventory is NativePlayerInventory player ? player.CheckCraft(recipe, slots) : InventoryFailure.Unavailable;

        internal static bool UsesFreeBuild(IInventory inventory) =>
            inventory is NativePlayerInventory { IsUsingCheatFreeBuild: true };

        internal static InventoryFailure Craft(IInventory? inventory, RecipeDefinition recipe) =>
            inventory is NativePlayerInventory { CanMutate: true } player ? player.Craft(recipe) : InventoryFailure.Unavailable;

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
            internal bool IsUsingCheatFreeBuild => _state.IsUsingCheatFreeBuild;

            protected override InventorySlot ReadSlot(int index)
            {
                var toolbar = _state.Toolbar;
                return Decode(index, index < toolbar.Count ? toolbar[index] : _state.Inventory[index - toolbar.Count]);
            }

            internal InventoryFailure CheckCraft(RecipeDefinition recipe, IReadOnlyList<InventorySlot> slots)
            {
                var output = recipe.OutputItem;
                var limit = StackLimit(output);
                if (limit == 0)
                {
                    return InventoryFailure.UnknownItem;
                }

                var space = 0;
                foreach (var slot in slots)
                {
                    space += Space(slot, output, limit);
                }
                var ingredients = IsUsingCheatFreeBuild ? Array.Empty<ItemCost>() : recipe.Ingredients;
                foreach (var ingredient in ingredients)
                {
                    if (StackLimit(ingredient.Item) == 0)
                    {
                        return InventoryFailure.UnknownItem;
                    }
                    var remaining = ingredient.Quantity;
                    for (var index = slots.Count - 1; index >= 0 && remaining > 0; index--)
                    {
                        var slot = slots[index];
                        if (slot.Item != ingredient.Item)
                        {
                            continue;
                        }
                        var used = Math.Min(remaining, slot.Quantity);
                        var left = slot.Quantity - used;
                        var after = new InventorySlot(index, left > 0 ? slot.Item : null, left);
                        space += Space(after, output, limit) - Space(slot, output, limit);
                        remaining -= used;
                    }
                    if (remaining > 0)
                    {
                        return InventoryFailure.InsufficientItems;
                    }
                }
                return space >= recipe.OutputQuantity ? InventoryFailure.None : InventoryFailure.InsufficientSpace;
            }

            internal InventoryFailure Craft(RecipeDefinition recipe) => IsUsingCheatFreeBuild
                ? TryAdd(recipe.OutputItem, recipe.OutputQuantity, allowPartial: false).Failure
                : TryExchange(recipe, slots => CheckCraft(recipe, slots));

            private static int Space(InventorySlot slot, ContentId output, int limit) =>
                slot.Item == null ? limit : slot.Item == output ? Math.Max(0, limit - slot.Quantity) : 0;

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
