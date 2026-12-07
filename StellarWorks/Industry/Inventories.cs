using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Gameplay;

namespace StellarWorks.Industry
{
    /// <summary>Describes the observed contents of one inventory slot.</summary>
    /// <param name="Index">The zero-based slot index.</param>
    /// <param name="Item">The item ID, or <see langword="null"/> for an empty slot.</param>
    /// <param name="Quantity">The number of items stored in the slot.</param>
    public readonly record struct InventorySlot(int Index, ContentId? Item, int Quantity);

    /// <summary>Identifies why an inventory operation could not accept the entire request.</summary>
    public enum InventoryFailure
    {
        /// <summary>The requested amount was accepted.</summary>
        None,

        /// <summary>The inventory cannot be changed in the current session or operation.</summary>
        Unavailable,

        /// <summary>The item has no supported inventory stack size.</summary>
        UnknownItem,

        /// <summary>The available item count is below the requested removal.</summary>
        InsufficientItems,

        /// <summary>The remaining stack and slot capacity is below the requested addition.</summary>
        InsufficientSpace,

        /// <summary>The underlying inventory operation failed and its changes were rolled back.</summary>
        MutationFailed
    }

    /// <summary>Reports the outcome of adding or removing items.</summary>
    /// <param name="Requested">The quantity requested by the caller.</param>
    /// <param name="Accepted">The quantity added or removed.</param>
    /// <param name="Failure">The reason any requested items could not be added or removed.</param>
    public readonly record struct InventoryResult(int Requested, int Accepted, InventoryFailure Failure)
    {
        /// <summary>Gets the portion of the request that was not accepted.</summary>
        public int Remaining => Requested - Accepted;
        /// <summary>Gets whether the full request succeeded.</summary>
        public bool Complete => Remaining == 0 && Failure == InventoryFailure.None;
    }

    /// <summary>Provides game-thread access to a tracked native inventory.</summary>
    /// <remarks>Read slots only while <see cref="IsValid"/> is <see langword="true"/>. Writes require a loaded, writable authoritative world.</remarks>
    public interface IInventory
    {
        /// <summary>Gets the inventory's owning entity, if available.</summary>
        IGameEntity? Owner { get; }
        /// <summary>Gets whether the inventory can still be read.</summary>
        bool IsValid { get; }
        /// <summary>Gets whether the inventory can currently accept changes.</summary>
        bool CanMutate { get; }
        /// <summary>Gets the number of slots in the inventory, including empty slots.</summary>
        int SlotCount { get; }
        /// <summary>Reads a snapshot of the current slots.</summary>
        /// <returns>A read-only list in slot order, including empty slots.</returns>
        IReadOnlyList<InventorySlot> GetSlots();
        /// <summary>Totals the contents of stacks for one item.</summary>
        /// <param name="item">The item ID to count.</param>
        /// <returns>The number of matching items in the inventory.</returns>
        int Count(ContentId item);
        /// <summary>Calculates how many more items of a given type can fit.</summary>
        /// <param name="item">The item ID to check.</param>
        /// <returns>The total free stack and slot capacity for the item, or zero for an unsupported item.</returns>
        int SpaceFor(ContentId item);
        /// <summary>Attempts to add a quantity of items to the inventory.</summary>
        /// <param name="item">The item ID to add.</param>
        /// <param name="quantity">The quantity requested, from 1 to 65,535.</param>
        /// <param name="allowPartial">Whether to fill the available space when it cannot hold the whole quantity.</param>
        /// <returns>The quantity added and any reason for a shortfall.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantity"/> is outside the supported range.</exception>
        /// <exception cref="AggregateException">The mutation failed and the previous inventory state could not be restored.</exception>
        InventoryResult TryAdd(ContentId item, int quantity, bool allowPartial = false);
        /// <summary>Attempts to remove a quantity of items from the inventory.</summary>
        /// <param name="item">The item ID to remove.</param>
        /// <param name="quantity">The quantity requested, from 1 to 65,535.</param>
        /// <param name="allowPartial">Whether to remove available items when the total is below the requested quantity.</param>
        /// <returns>The quantity removed and any reason for a shortfall.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantity"/> is outside the supported range.</exception>
        /// <exception cref="AggregateException">The mutation failed and the previous inventory state could not be restored.</exception>
        InventoryResult TryRemove(ContentId item, int quantity, bool allowPartial = false);
    }

    internal abstract class InventoryContainer : IInventory
    {
        private readonly GameplayServices _gameplay;
        private bool _busy;
        protected InventoryContainer(WorldView world, GameplayServices gameplay) => (World, _gameplay) = (world, gameplay);
        protected WorldView World { get; }

        public abstract IGameEntity? Owner { get; }
        public abstract bool IsValid { get; }
        public bool CanMutate => IsValid && !_busy && World.CanMutate;
        public int SlotCount
        {
            get
            {
                Readable();
                return Capacity;
            }
        }

        protected abstract int Capacity { get; }
        protected abstract InventorySlot ReadSlot(int index);
        protected abstract int StackLimit(ContentId item);
        protected abstract void Change(ContentId item, int quantity);
        protected abstract void Restore(InventorySlot[] snapshot);

        public IReadOnlyList<InventorySlot> GetSlots()
        {
            Readable();
            return Array.AsReadOnly(Snapshot());
        }

        public int Count(ContentId item)
        {
            Readable();
            var total = 0;
            for (var i = 0; i < Capacity; i++)
            {
                var slot = ReadSlot(i);
                if (slot.Item == item)
                {
                    total += slot.Quantity;
                }
            }
            return total;
        }

        public int SpaceFor(ContentId item)
        {
            Readable();
            var limit = StackLimit(item);
            return limit == 0 ? 0 : Free(item, limit);
        }

        protected int Free(ContentId item, int limit)
        {
            var result = 0;
            for (var i = 0; i < Capacity; i++)
            {
                var slot = ReadSlot(i);
                if (!slot.Item.HasValue)
                {
                    result += limit;
                }
                else if (slot.Item == item)
                {
                    result += Math.Max(0, limit - slot.Quantity);
                }
            }
            return result;
        }

        public InventoryResult TryAdd(ContentId item, int quantity, bool allowPartial = false) => Mutate(item, quantity, true, allowPartial);
        public InventoryResult TryRemove(ContentId item, int quantity, bool allowPartial = false) => Mutate(item, quantity, false, allowPartial);

        protected InventoryFailure TryExchange(RecipeDefinition recipe, Func<InventorySlot[], InventoryFailure> preflight)
        {
            World.CheckThread();
            if (!CanMutate)
            {
                return InventoryFailure.Unavailable;
            }
            var before = Snapshot();
            var failure = preflight(before);
            if (failure != InventoryFailure.None)
            {
                return failure;
            }

            return Commit(before, () =>
            {
                foreach (var ingredient in recipe.Ingredients)
                {
                    Apply(ingredient.Item, -ingredient.Quantity);
                }
                Apply(recipe.OutputItem, recipe.OutputQuantity);
            });
        }

        private InventoryResult Mutate(ContentId item, int quantity, bool add, bool partial)
        {
            World.CheckThread();
            ValidateQuantity(quantity);
            if (!CanMutate)
            {
                return new(quantity, 0, InventoryFailure.Unavailable);
            }
            var limit = StackLimit(item);
            if (limit == 0)
            {
                return new(quantity, 0, InventoryFailure.UnknownItem);
            }
            var available = add ? Free(item, limit) : Count(item);
            var failure = add ? InventoryFailure.InsufficientSpace : InventoryFailure.InsufficientItems;
            if (available == 0 || available < quantity && !partial)
            {
                return new(quantity, 0, failure);
            }

            var amount = Math.Min(quantity, available);
            var committed = Commit(Snapshot(), () => Apply(item, add ? amount : -amount));
            if (committed != InventoryFailure.None)
            {
                return new(quantity, 0, committed);
            }
            return new(quantity, amount, amount == quantity ? InventoryFailure.None : failure);
        }

        private InventoryFailure Commit(InventorySlot[] before, Action change)
        {
            _busy = true;
            World.EnterPolicy();
            try
            {
                change();
                return InventoryFailure.None;
            }
            catch (Exception error)
            {
                Rollback(before, error);
                return InventoryFailure.MutationFailed;
            }
            finally
            {
                World.ExitPolicy();
                _busy = false;
            }
        }

        private void Apply(ContentId item, int quantity)
        {
            var before = Count(item);
            Change(item, quantity);
            if (Count(item) != before + quantity)
            {
                throw new InvalidOperationException("Inventory changed by an unexpected amount during a synchronous transaction.");
            }
        }

        private InventorySlot[] Snapshot()
        {
            var slots = new InventorySlot[Capacity];
            for (var i = 0; i < slots.Length; i++)
            {
                slots[i] = ReadSlot(i);
            }
            return slots;
        }

        private void Rollback(InventorySlot[] before, Exception error)
        {
            try
            {
                Restore(before);
            }
            catch (Exception rollback)
            {
                var failure = new AggregateException("Inventory rollback could not restore its pre-operation slots.", error, rollback);
                ReportRollbackFailure(failure);
                throw failure;
            }
            _gameplay.Log($"Inventory operation rolled back: {error}");
        }

        protected virtual void ReportRollbackFailure(Exception error) => _gameplay.Log(error.ToString());

        private void Readable()
        {
            World.CheckThread();
            if (!IsValid)
            {
                throw new InvalidOperationException("This inventory is no longer available.");
            }
        }

        private static void ValidateQuantity(int quantity)
        {
            if (quantity is < 1 or > 65_535)
            {
                throw new ArgumentOutOfRangeException(nameof(quantity));
            }
        }
    }

    internal abstract class SlotInventory : InventoryContainer
    {
        protected SlotInventory(WorldView world, GameplayServices gameplay) : base(world, gameplay) { }
        protected abstract void WriteSlot(InventorySlot slot);

        protected override void Change(ContentId item, int quantity)
        {
            if (quantity < 0)
            {
                var remaining = -quantity;
                for (var i = 0; i < Capacity && remaining > 0; i++)
                {
                    var slot = ReadSlot(i);
                    if (slot.Item != item)
                    {
                        continue;
                    }
                    var moved = Math.Min(slot.Quantity, remaining);
                    var left = slot.Quantity - moved;
                    WriteSlot(new InventorySlot(i, left == 0 ? null : item, left));
                    remaining -= moved;
                }
                return;
            }

            var limit = StackLimit(item);
            for (var pass = 0; pass < 2 && quantity > 0; pass++)
            {
                for (var i = 0; i < Capacity && quantity > 0; i++)
                {
                    var slot = ReadSlot(i);
                    if (slot.Item != (pass == 0 ? item : (ContentId?)null))
                    {
                        continue;
                    }
                    var moved = Math.Min(Math.Max(0, limit - slot.Quantity), quantity);
                    if (moved == 0)
                    {
                        continue;
                    }
                    WriteSlot(new InventorySlot(i, item, slot.Quantity + moved));
                    quantity -= moved;
                }
            }
        }

        protected override void Restore(InventorySlot[] snapshot)
        {
            foreach (var slot in snapshot)
            {
                if (slot != ReadSlot(slot.Index))
                {
                    WriteSlot(slot);
                }
            }
        }
    }
}
