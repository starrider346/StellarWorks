using Newtonsoft.Json;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Contains IDs for common native fluids.</summary>
    public static class NativeFluidIds
    {
        /// <summary>The ID of the native oxygen fluid.</summary>
        public static readonly ContentId Oxygen = Item.Native.Oxygen;
        /// <summary>The ID of the native ethanol fluid.</summary>
        public static readonly ContentId Ethanol = Item.Native.Ethanol;

        internal static ContentId? FromNumber(uint id) => id switch
        {
            0 => null,
            108 => Oxygen,
            111 => Ethanol,
            _ => Item.FromID(id)
        };

        internal static ContentId FromConfiguration(ComponentConfiguration config)
        {
            var id = ContentId.Parse(config.Get<string>("fluid") ?? throw new InvalidDataException("'fluid' is required."));
            return ContentRegistry.ValidReference(id) ? id : throw new InvalidDataException($"Invalid fluid ID '{id}'.");
        }
    }

    /// <summary>Describes a fluid quantity and the item's identity in the current registry.</summary>
    /// <param name="ItemNumber">The game's numeric item ID, or zero when no number is available.</param>
    /// <param name="Quantity">The amount in game fluid units.</param>
    public readonly record struct FluidContents(uint ItemNumber, float Quantity)
    {
        /// <summary>Gets or sets the stable content ID when the fluid is registered by a mod.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ContentId? RegisteredFluid { get; init; }

        /// <summary>Gets the stable fluid ID, using the native item number when a registered fluid ID is unavailable.</summary>
        [JsonIgnore]
        public ContentId? FluidId => RegisteredFluid ?? NativeFluidIds.FromNumber(ItemNumber);
    }

    /// <summary>Stores one fluid through a native tank connection.</summary>
    /// <remarks>Declare exactly one fluid socket and set <c>socket</c> to its ID. Set <c>capacity</c> to a positive quantity of at most 1,000,000 game fluid units.</remarks>
    public sealed class FluidStorage : ResourcePortComponent
    {
        internal const float MaximumQuantity = 1_000_000f;
        private FluidContents _contents;
        internal Func<ContentId, float, float>? Fill { private get; set; }

        internal FluidStorage(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config))
        {
            Capacity = ResourceDefinitions.Number(config, "capacity", MaximumQuantity);
            if (Capacity <= 0)
            {
                throw new ArgumentOutOfRangeException("capacity", "Tank capacity must be positive.");
            }
        }

        /// <summary>Gets the tank capacity in game fluid units.</summary>
        public float Capacity { get; }

        /// <summary>Gets the current fluid quantity and identity as exposed by the solver.</summary>
        [Replicate("contents")]
        public FluidContents Contents
        {
            get => _contents;
            private set
            {
                if (!float.IsFinite(value.Quantity) || value.Quantity < 0 || value.Quantity > Capacity ||
                    value.Quantity > 0 && (value.ItemNumber == 0 && !value.RegisteredFluid.HasValue ||
                        value.RegisteredFluid is { } id && (!id.IsValid || id.Owner == "native")))
                {
                    throw new InvalidDataException("Fluid storage contains an invalid item or quantity.");
                }
                _contents = value.Quantity == 0 ? default : value;
            }
        }

        /// <summary>Gets the state used to save the tank. Registered fluids use their stable content IDs across sessions.</summary>
        [Persist("contents")]
        public FluidContents StoredContents
        {
            get => Contents.RegisteredFluid.HasValue ? Contents with { ItemNumber = 0 } : Contents;
            private set => Contents = value;
        }

        /// <summary>Gets the latest net flow reported by the native solver in game fluid units per second.</summary>
        [Replicate("netRate")]
        public float NetRate { get; private set; }

        /// <summary>Adds as much of the requested fluid as this tank can accept.</summary>
        /// <param name="fluid">The native or registered fluid ID. The tank must be empty or contain this fluid.</param>
        /// <param name="quantity">The finite, nonnegative quantity to add in game fluid units.</param>
        /// <returns>The quantity added, or zero if the tank cannot accept the fluid.</returns>
        /// <remarks>
        /// Call on the game thread in the loaded authoritative world. A tank on a fluid network can be filled during
        /// <see cref="ResourceEvents.BeforeFluidBalance"/>, subject to the network's fluid type and receiving capacity.
        /// A disconnected tank can also be filled from <see cref="PartComponent.OnServerTick"/>.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantity"/> is negative or nonfinite.</exception>
        public float TryFill(ContentId fluid, float quantity)
        {
            AttachedPart?.Session?.CheckThread();
            if (!float.IsFinite(quantity) || quantity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(quantity), "The fill quantity must be finite and nonnegative.");
            }
            return quantity > 0 && fluid.IsValid ? Fill?.Invoke(fluid, quantity) ?? 0 : 0;
        }

        internal void Record(FluidContents contents, float rate)
        {
            if (contents == Contents && NetRate == rate)
            {
                return;
            }
            Contents = contents;
            NetRate = rate;
            MarkStateDirty();
        }
    }

    /// <summary>Provides rate controls and readings for built-in fluid transfer components.</summary>
    public abstract class FluidTransferComponent : ResourceComponent
    {
        private float _rate;

        private protected FluidTransferComponent(string socket, ComponentConfiguration config) : base(socket, config.Get("enabled", true)) =>
            _rate = ResourceDefinitions.Number(config, "ratePerSecond", FluidStorage.MaximumQuantity);

        /// <summary>Gets or sets the target transfer rate, from zero to 1,000,000 game fluid units per second.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The rate is nonfinite or outside this range.</exception>
        /// <exception cref="InvalidOperationException">The part cannot change resource controls in its current role or state.</exception>
        [Persist("ratePerSecond"), Replicate("ratePerSecond")]
        public float RatePerSecond
        {
            get => _rate;
            set => SetControl(ref _rate, ResourceDefinitions.InRange(value, FluidStorage.MaximumQuantity, nameof(RatePerSecond)));
        }

        /// <summary>Gets the transfer rate achieved in the latest step, in game fluid units per second.</summary>
        [Replicate("actualRatePerSecond")]
        public float ActualRatePerSecond { get; private set; }

        internal void Record(float rate)
        {
            if (ActualRatePerSecond == rate)
            {
                return;
            }
            ActualRatePerSecond = rate;
            MarkStateDirty();
        }
    }

    /// <summary>Adds a configured fluid to the network through a fluid socket.</summary>
    /// <remarks>Configure <c>socket</c>, <c>fluid</c> as a namespaced item ID, and <c>ratePerSecond</c>. The optional <c>enabled</c> flag defaults to true.</remarks>
    public sealed class FluidProducer : FluidTransferComponent
    {
        internal FluidProducer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config) =>
            FluidId = NativeFluidIds.FromConfiguration(config);
        /// <summary>Gets the ID of the fluid this producer adds.</summary>
        public ContentId FluidId { get; }
    }

    /// <summary>Takes a configured fluid from the network through a fluid socket.</summary>
    /// <remarks>Configure <c>socket</c>, <c>fluid</c> as a namespaced item ID, and <c>ratePerSecond</c>. The optional <c>enabled</c> flag defaults to true.</remarks>
    public sealed class FluidConsumer : FluidTransferComponent
    {
        internal FluidConsumer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config) =>
            FluidId = NativeFluidIds.FromConfiguration(config);
        /// <summary>Gets the ID of the fluid this consumer takes.</summary>
        public ContentId FluidId { get; }
    }

    /// <summary>Moves fluid from an inlet network to a separate outlet network.</summary>
    /// <remarks>
    /// Configure <c>input</c> and <c>output</c> with separate fluid socket IDs, and supply <c>ratePerSecond</c>.
    /// Both <c>enabled</c> and <c>requiresPower</c> default to true. A pump that requires power needs an operational <see cref="PowerConsumer"/> on the same part.
    /// </remarks>
    public sealed class FluidPump : FluidTransferComponent
    {
        internal FluidPump(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config, "input"), config)
        {
            OutputSocketId = ResourceDefinitions.Socket(config, "output");
            RequiresPower = config.Get("requiresPower", true);
        }

        /// <summary>Gets the ID of the outlet socket.</summary>
        public string OutputSocketId { get; }
        /// <summary>Gets the live outlet port, if available.</summary>
        public IResourcePort? Output => AttachedPart?.Resources.GetPort(OutputSocketId);
        /// <summary>Gets whether the pump needs power to transfer fluid.</summary>
        public bool RequiresPower { get; }
    }
}
