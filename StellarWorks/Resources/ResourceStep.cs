using Ships.Cables.Fluids;
using StellarWorks.API;
using StellarWorks.Game.Internal;
using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public enum FluidDirection { Input, Output }

    public readonly record struct FluidLeg(IResourcePort? Port, ContentId Fluid, FluidDirection Direction, double Quantity);

    public readonly record struct InventoryDebit(PartContext Part, ContentId Item, int Quantity);

    public sealed class ResourceStep
    {
        private readonly NativeWorld _world;
        private readonly NativeContent _content;
        private readonly FluidsServerTracker _tracker;
        private readonly bool _settling;
        private bool _closed;

        internal ResourceStep(NativeWorld world, NativeContent content, FluidsServerTracker tracker,
            long number, float seconds, bool settling) =>
            (_world, _content, _tracker, Number, Seconds, _settling) = (world, content, tracker, number, seconds, settling);

        public IWorld World => _world.View;
        public long Number { get; }
        public float Seconds { get; }

        public bool IsSimulated(PartContext part)
        {
            Check();
            return _world.IsSimulated(part);
        }

        public double Available(IResourcePort? port, ContentId fluid) => Capacity(port, fluid, FluidDirection.Input);
        public double Room(IResourcePort? port, ContentId fluid) => Capacity(port, fluid, FluidDirection.Output);

        public IReadOnlyList<double> Allocate(IReadOnlyList<IReadOnlyList<FluidLeg>> recipes)
        {
            Check();
            var requests = new Transfer[]?[recipes.Count];
            var demand = new Dictionary<(FluidGroupServerState, FluidDirection), double>();
            var types = new Dictionary<FluidGroupServerState, uint>();
            var conflicts = new HashSet<FluidGroupServerState>();
            for (var i = 0; i < recipes.Count; i++)
            {
                if (!Resolve(recipes[i], out var recipe))
                {
                    continue;
                }
                requests[i] = recipe;
                foreach (var leg in recipe)
                {
                    if (types.TryGetValue(leg.Group, out var type) && type != leg.Item)
                    {
                        conflicts.Add(leg.Group);
                    }
                    else
                    {
                        types[leg.Group] = leg.Item;
                    }
                    var key = (leg.Group, leg.Direction);
                    demand.TryGetValue(key, out var total);
                    demand[key] = total + leg.Quantity;
                }
            }

            var fractions = new double[requests.Length];
            for (var i = 0; i < requests.Length; i++)
            {
                if (requests[i] is not { Length: > 0 } recipe)
                {
                    continue;
                }
                var fraction = 1d;
                foreach (var leg in recipe)
                {
                    fraction = Math.Min(fraction, conflicts.Contains(leg.Group) ? 0 :
                    Capacity(leg.Group, leg.Item, leg.Direction) / demand[(leg.Group, leg.Direction)]);
                }
                fractions[i] = fraction;
            }
            return fractions;
        }

        public bool TryTransfer(IReadOnlyList<FluidLeg> legs, InventoryDebit? debit = null)
        {
            Check();
            if (!Resolve(legs, out var recipe) || recipe.Length == 0)
            {
                return false;
            }
            foreach (var leg in recipe)
            {
                if (NativeQuantity(leg.Quantity) <= 0 || NativeQuantity(leg.Quantity) > Capacity(leg.Group, leg.Item, leg.Direction))
                {
                    return false;
                }
            }

            if (debit is { } payment)
            {
                if (payment.Quantity <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(debit));
                }
                if (!_world.IsSimulated(payment.Part) || payment.Part.Inventory is not { } storage ||
                    legs.Any(leg => leg.Quantity > 0 && !ReferenceEquals(leg.Port?.Part, payment.Part.Entity)) ||
                    !storage.TryRemove(payment.Item, payment.Quantity).Complete)
                {
                    return false;
                }
            }

            foreach (var leg in recipe)
            {
                var quantity = NativeQuantity(leg.Quantity);
                if (leg.Direction == FluidDirection.Input)
                {
                    leg.Group.RemoveFluid(quantity);
                }
                else
                {
                    leg.Group.AddFluid(leg.Item, quantity);
                }
            }
            return true;
        }

        public void SetThrust(ThrustOutput output, float newtons)
        {
            Check();
            if (!_settling || !_world.IsSimulated(output.Part))
            {
                throw new InvalidOperationException("Thrust requires a simulated part during fluid settlement.");
            }
            output.Record(Number, newtons);
        }

        private bool Resolve(IReadOnlyList<FluidLeg> legs, out Transfer[] transfers)
        {
            var resolved = new Dictionary<FluidGroupServerState, Transfer>();
            foreach (var leg in legs)
            {
                if (!double.IsFinite(leg.Quantity) || leg.Quantity < 0 || leg.Quantity > float.MaxValue ||
                    !Enum.IsDefined(typeof(FluidDirection), leg.Direction))
                {
                    throw new ArgumentOutOfRangeException(nameof(legs), "Fluid legs need finite native quantities and a direction.");
                }
                if (leg.Quantity == 0)
                {
                    continue;
                }
                var item = _content.FluidNumber(leg.Fluid);
                var group = _world.Resources.FluidGroup(_tracker, leg.Port);
                if (group == null || Capacity(group, item, leg.Direction) <= 0)
                {
                    transfers = Array.Empty<Transfer>();
                    return false;
                }
                if (resolved.TryGetValue(group, out var previous))
                {
                    if (previous.Item != item || previous.Direction != leg.Direction || previous.Quantity + leg.Quantity > float.MaxValue)
                    {
                        transfers = Array.Empty<Transfer>();
                        return false;
                    }
                    resolved[group] = previous with { Quantity = previous.Quantity + leg.Quantity };
                }
                else
                {
                    resolved.Add(group, new Transfer(group, item, leg.Direction, leg.Quantity));
                }
            }
            transfers = resolved.Values.ToArray();
            return true;
        }

        private double Capacity(IResourcePort? port, ContentId fluid, FluidDirection direction)
        {
            Check();
            var item = _content.FluidNumber(fluid);
            var group = _world.Resources.FluidGroup(_tracker, port);
            return group == null ? 0 : Capacity(group, item, direction);
        }

        private static double Capacity(FluidGroupServerState group, uint item, FluidDirection direction)
        {
            var quantity = direction == FluidDirection.Input
                ? group.FluidItemId == item ? group.Available : 0
                : group.FluidItemId == 0 || group.FluidItemId == item ? group.ReceivingCapacity : 0;
            return float.IsFinite(quantity) ? Math.Max(0, quantity) : 0;
        }

        private static float NativeQuantity(double quantity)
        {
            var rounded = (float)quantity;
            return rounded <= quantity ? rounded : BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(rounded) - 1);
        }

        private void Check()
        {
            _world.View.CheckThread();
            if (_closed || !_world.View.CanMutate)
            {
                throw new InvalidOperationException("The authoritative resource callback has ended or cannot mutate the world.");
            }
        }

        internal void Close() => _closed = true;

        private readonly record struct Transfer(FluidGroupServerState Group, uint Item, FluidDirection Direction, double Quantity);
    }
}
