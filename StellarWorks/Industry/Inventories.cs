using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Gameplay;

namespace StellarWorks.Industry
{
    public readonly record struct InventorySlot(int Index, ContentId? Item, int Quantity);

    public enum InventoryFailure
    {
        None, Unavailable, UnknownItem, InsufficientItems, InsufficientSpace, MutationFailed
    }

    public readonly record struct InventoryResult(int Requested, int Accepted, InventoryFailure Failure)
    {
        public int Remaining => Requested - Accepted;
        public bool Complete => Remaining == 0 && Failure == InventoryFailure.None;
    }

    public interface IInventory
    {
        IGameEntity? Owner { get; }
        bool IsValid { get; }
        bool CanMutate { get; }
        int SlotCount { get; }
        IReadOnlyList<InventorySlot> GetSlots();
        int Count(ContentId item);
        int SpaceFor(ContentId item);
        InventoryResult TryAdd(ContentId item, int quantity, bool allowPartial = false);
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
