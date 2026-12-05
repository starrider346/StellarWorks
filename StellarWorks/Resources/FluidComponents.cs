using Newtonsoft.Json;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public static class NativeFluidIds
    {
        public static readonly ContentId Oxygen = Item.Native.Oxygen;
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

    public readonly record struct FluidContents(uint ItemNumber, float Quantity)
    {
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ContentId? RegisteredFluid { get; init; }

        [JsonIgnore]
        public ContentId? FluidId => RegisteredFluid ?? NativeFluidIds.FromNumber(ItemNumber);
    }

    public sealed class FluidStorage : ResourcePortComponent
    {
        internal const float MaximumQuantity = 1_000_000f;
        private FluidContents _contents;

        internal FluidStorage(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config))
        {
            Capacity = ResourceDefinitions.Number(config, "capacity", MaximumQuantity);
            if (Capacity <= 0)
            {
                throw new ArgumentOutOfRangeException("capacity", "Tank capacity must be positive.");
            }
        }

        public float Capacity { get; }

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

        [Persist("contents")]
        public FluidContents StoredContents
        {
            get => Contents.RegisteredFluid.HasValue ? Contents with { ItemNumber = 0 } : Contents;
            private set => Contents = value;
        }

        [Replicate("netRate")]
        public float NetRate { get; private set; }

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

    public abstract class FluidTransferComponent : ResourceComponent
    {
        private float _rate;

        private protected FluidTransferComponent(string socket, ComponentConfiguration config) : base(socket, config.Get("enabled", true)) =>
            _rate = ResourceDefinitions.Number(config, "ratePerSecond", FluidStorage.MaximumQuantity);

        [Persist("ratePerSecond"), Replicate("ratePerSecond")]
        public float RatePerSecond
        {
            get => _rate;
            set => SetControl(ref _rate, ResourceDefinitions.InRange(value, FluidStorage.MaximumQuantity, nameof(RatePerSecond)));
        }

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

    public sealed class FluidProducer : FluidTransferComponent
    {
        internal FluidProducer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config) =>
            FluidId = NativeFluidIds.FromConfiguration(config);
        public ContentId FluidId { get; }
    }

    public sealed class FluidConsumer : FluidTransferComponent
    {
        internal FluidConsumer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config) =>
            FluidId = NativeFluidIds.FromConfiguration(config);
        public ContentId FluidId { get; }
    }

    public sealed class FluidPump : FluidTransferComponent
    {
        internal FluidPump(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config, "input"), config)
        {
            OutputSocketId = ResourceDefinitions.Socket(config, "output");
            RequiresPower = config.Get("requiresPower", true);
        }

        public string OutputSocketId { get; }
        public IResourcePort? Output => AttachedPart?.Resources.GetPort(OutputSocketId);
        public bool RequiresPower { get; }
    }
}
