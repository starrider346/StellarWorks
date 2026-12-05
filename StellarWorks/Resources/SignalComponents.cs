using StellarWorks.API;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public readonly record struct SignalReading(bool HasSignal, double Value);

    public sealed class SignalInput : ResourceComponent
    {
        internal SignalInput(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true)) { }

        [Replicate("reading")]
        public SignalReading Reading { get; private set; }

        internal void Record(SignalReading reading)
        {
            if (Reading == reading)
            {
                return;
            }
            Reading = reading;
            MarkStateDirty();
        }
    }

    public sealed class SignalOutput : ResourceComponent
    {
        private double _value;
        internal SignalOutput(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true)) =>
            _value = Validate(config.Get("value", 0d), "value");

        [Persist("value"), Replicate("value")]
        public double Value
        {
            get => _value;
            set => SetControl(ref _value, Validate(value, nameof(Value)));
        }

        internal static double Validate(double value, string parameter) =>
            double.IsFinite(value) && Math.Abs(value) <= float.MaxValue ? value :
                throw new ArgumentOutOfRangeException(parameter, "Signal output must be finite and representable by native float consumers.");
    }

    public sealed class SignalGate : PartComponent
    {
        internal SignalGate(ComponentConfiguration config)
        {
            TargetComponent = TargetOf(config);
            MinimumValue = SignalOutput.Validate(config.Get("minimumValue", .5d), "minimumValue");
        }

        public ContentId TargetComponent { get; }
        public double MinimumValue { get; }
        public bool IsOpen => Part.GetComponent<SignalInput>() is { Enabled: true, Reading: { HasSignal: true } reading } && reading.Value >= MinimumValue;

        internal bool Allows(ContentId component) => component != TargetComponent || IsOpen;

        internal static ContentId TargetOf(ComponentConfiguration config)
        {
            var id = ContentId.Parse(config.Get<string>("target") ?? throw new InvalidDataException("'target' is required."));
            if (id != ResourceComponentIds.PowerProducer && id != ResourceComponentIds.PowerConsumer && id != ResourceComponentIds.PowerStorage &&
                id != ResourceComponentIds.FluidProducer && id != ResourceComponentIds.FluidConsumer && id != ResourceComponentIds.FluidPump)
            {
                throw new InvalidDataException($"Signal gate cannot control '{id}'. Specify a switchable electrical participant or fluid transfer component.");
            }
            return id;
        }
    }
}
