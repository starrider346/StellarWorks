using Ships.Cables.Fluids;
using StellarWorks.API;
using StellarWorks.Game.Internal;
using StellarWorks.Gameplay;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Describes the direction of a fluid leg relative to the caller's operation.</summary>
    public enum FluidDirection
    {
        /// <summary>Removes fluid from the connected network.</summary>
        Input,

        /// <summary>Adds fluid to the connected network.</summary>
        Output
    }

    /// <summary>Describes one input or output of a custom fluid transfer.</summary>
    /// <param name="Port">The fluid port that connects to the network. A missing port cannot serve a positive quantity.</param>
    /// <param name="Fluid">The content ID of the fluid to transfer.</param>
    /// <param name="Direction">Whether the operation withdraws or supplies fluid.</param>
    /// <param name="Quantity">The finite nonnegative amount for this step, in game fluid units.</param>
    public readonly record struct FluidLeg(IResourcePort? Port, ContentId Fluid, FluidDirection Direction, double Quantity);

    /// <summary>Specifies an item cost to pay from a part's inventory before transferring fluid.</summary>
    /// <param name="Part">The simulated part whose inventory pays the cost and whose ports perform the transfer.</param>
    /// <param name="Item">The solid item ID to remove.</param>
    /// <param name="Quantity">The positive quantity to remove in full.</param>
    public readonly record struct InventoryDebit(PartContext Part, ContentId Item, int Quantity);

    /// <summary>Provides access to one authority-side resource step.</summary>
    /// <remarks>Use the step on the game thread in its <see cref="ResourceEvents.BeforePower"/> or <see cref="ResourceEvents.BeforeFluidBalance"/> callback.</remarks>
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

        /// <summary>Gets the authoritative world running the step.</summary>
        public IWorld World => _world.View;
        /// <summary>Gets the current step number, shared by both callbacks for this step.</summary>
        public long Number { get; }
        /// <summary>Gets the duration of the step in seconds.</summary>
        public float Seconds { get; }

        /// <summary>Tests whether a part is participating in the current authoritative simulation.</summary>
        /// <param name="part">The part context to check.</param>
        /// <returns><see langword="true"/> when the part is live and simulated.</returns>
        public bool IsSimulated(PartContext part)
        {
            Check();
            return _world.IsSimulated(part);
        }

        /// <summary>Measures how much of a fluid can be drawn from a connected network.</summary>
        /// <param name="port">The fluid port to query.</param>
        /// <param name="fluid">The native or registered fluid ID.</param>
        /// <returns>The available quantity, or zero if the port cannot supply this fluid.</returns>
        public double Available(IResourcePort? port, ContentId fluid) => Capacity(port, fluid, FluidDirection.Input);
        /// <summary>Measures how much of a fluid a connected network can accept.</summary>
        /// <param name="port">The fluid port to query.</param>
        /// <param name="fluid">The native or registered fluid ID.</param>
        /// <returns>The available receiving capacity, or zero if the port cannot receive this fluid.</returns>
        public double Room(IResourcePort? port, ContentId fluid) => Capacity(port, fluid, FluidDirection.Output);

        /// <summary>Calculates a feasible fraction for each coupled transfer request against the current networks.</summary>
        /// <param name="recipes">One list of fluid input and output legs per request. Supply quantities for the step.</param>
        /// <returns>A fraction from zero to one for each request in input order. Each fraction applies to all its legs.</returns>
        /// <remarks>Requests share capacity for each network and direction. This calculation leaves the capacity available until transfers are made.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">A leg has an invalid quantity or direction.</exception>
        /// <exception cref="InvalidOperationException">The resource callback is closed or the session cannot mutate.</exception>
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

        /// <summary>Attempts a coupled fluid transfer after checking its network capacities and optional item cost.</summary>
        /// <param name="legs">The input and output quantities for this step. Supply already scaled quantities when using <see cref="Allocate"/>.</param>
        /// <param name="debit">An optional full inventory removal from the part that owns the positive transfer legs.</param>
        /// <returns><see langword="true"/> when all legs were accepted. Zero quantities are ignored and accepted quantities round down to native precision.</returns>
        /// <exception cref="ArgumentOutOfRangeException">A leg has an invalid quantity or direction, or the inventory quantity is outside its supported range.</exception>
        /// <exception cref="InvalidOperationException">The resource callback is closed or the session cannot mutate.</exception>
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

        /// <summary>Sets the thrust contributed by a simulated part for this step.</summary>
        /// <param name="output">The thrust component on the simulated part.</param>
        /// <param name="newtons">The force magnitude, from zero through <see cref="ThrustOutput.MaximumNewtons"/>.</param>
        /// <remarks>Call during <see cref="ResourceEvents.BeforeFluidBalance"/>. The force points opposite to the part's up axis.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The force is nonfinite or outside the supported range.</exception>
        /// <exception cref="InvalidOperationException">The step is outside fluid settlement or the part cannot apply thrust.</exception>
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
