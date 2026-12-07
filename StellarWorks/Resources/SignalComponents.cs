using StellarWorks.API;
using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Describes the signal observed by an input in the latest sample.</summary>
    /// <param name="HasSignal">Whether an enabled input on a connected network observed a finite value.</param>
    /// <param name="Value">The scalar signal value when present.</param>
    public readonly record struct SignalReading(bool HasSignal, double Value);

    /// <summary>Reads a scalar value from a declared signal socket.</summary>
    /// <remarks>Configure <c>socket</c> when adding the component. The optional <c>enabled</c> flag defaults to true.</remarks>
    public sealed class SignalInput : ResourceComponent
    {
        internal SignalInput(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true)) { }

        /// <summary>Gets the latest signal sample at this input.</summary>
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

    /// <summary>Supplies a scalar value to a native signal network.</summary>
    /// <remarks>Configure <c>socket</c> when adding the component. The optional <c>value</c> defaults to zero and <c>enabled</c> defaults to true.</remarks>
    public sealed class SignalOutput : ResourceComponent
    {
        private double _value;
        internal SignalOutput(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true)) =>
            _value = Validate(config.Get("value", 0d), "value");

        /// <summary>Gets or sets the scalar sent through the component's signal socket when enabled.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is nonfinite or outside the magnitude supported by <see cref="float"/>.</exception>
        /// <exception cref="InvalidOperationException">The part cannot change resource controls in its current role or state.</exception>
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

    /// <summary>Gates a resource component's operation on a signal input on the same part.</summary>
    /// <remarks>
    /// The part needs a <see cref="SignalInput"/> and the switchable power or fluid component identified by <c>target</c>.
    /// The optional <c>minimumValue</c> threshold defaults to 0.5.
    /// </remarks>
    public sealed class SignalGate : PartComponent
    {
        internal SignalGate(ComponentConfiguration config)
        {
            TargetComponent = TargetOf(config);
            MinimumValue = SignalOutput.Validate(config.Get("minimumValue", .5d), "minimumValue");
        }

        /// <summary>Gets the ID of the resource component controlled by the gate.</summary>
        public ContentId TargetComponent { get; }
        /// <summary>Gets the minimum signal value that opens the gate.</summary>
        public double MinimumValue { get; }
        /// <summary>Gets whether an enabled signal input is present and its signal meets the threshold.</summary>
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
