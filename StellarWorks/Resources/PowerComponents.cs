using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Supplies power through a declared power socket.</summary>
    /// <remarks>Configure <c>socket</c> and <c>maximumOutputWatts</c> when adding the component. The optional <c>enabled</c> flag defaults to true.</remarks>
    public sealed class PowerProducer : ResourceComponent
    {
        private float _limit;

        internal PowerProducer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true))
        {
            MaximumOutputWatts = ResourceDefinitions.Rate(config, "maximumOutputWatts");
            _limit = MaximumOutputWatts;
        }

        /// <summary>Gets the configured generation capacity in watts.</summary>
        public float MaximumOutputWatts { get; }

        /// <summary>Gets or sets the current generation limit, from zero through <see cref="MaximumOutputWatts"/>.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The limit is nonfinite or outside this range.</exception>
        /// <exception cref="InvalidOperationException">The part cannot change resource controls in its current role or state.</exception>
        [Persist("outputLimitWatts"), Replicate("outputLimitWatts")]
        public float OutputLimitWatts
        {
            get => _limit;
            set => SetControl(ref _limit, ResourceDefinitions.InRange(value, MaximumOutputWatts, nameof(OutputLimitWatts)));
        }

        /// <summary>Gets the actual power supplied through the socket in the latest step, in watts.</summary>
        [Replicate("deliveredWatts")]
        public float DeliveredWatts { get; private set; }

        internal void Record(float watts)
        {
            if (DeliveredWatts == watts)
            {
                return;
            }
            DeliveredWatts = watts;
            MarkStateDirty();
        }
    }

    /// <summary>Classifies how a consumer's effective request was supplied.</summary>
    public enum PowerSupply
    {
        /// <summary>The consumer has no connected power network.</summary>
        Disconnected,

        /// <summary>The consumer is connected with an effective request of zero watts.</summary>
        Idle,

        /// <summary>The consumer requested power and received none.</summary>
        Unpowered,

        /// <summary>The network fulfilled only part of the request.</summary>
        Partial,

        /// <summary>The network fulfilled the full request.</summary>
        Full
    }

    /// <summary>Requests power through a declared power socket.</summary>
    /// <remarks>
    /// Configure <c>socket</c> and <c>requestedWatts</c> when adding the component.
    /// The optional <c>minimumOperatingWatts</c> defaults to the initial request and accepts values from zero through that request.
    /// The optional <c>enabled</c> flag defaults to true.
    /// </remarks>
    public sealed class PowerConsumer : ResourceComponent
    {
        private float _requested;

        internal PowerConsumer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true))
        {
            _requested = ResourceDefinitions.Rate(config, "requestedWatts");
            MinimumOperatingWatts = ResourceDefinitions.InRange(config.Get("minimumOperatingWatts", _requested), _requested,
                "minimumOperatingWatts");
        }

        /// <summary>Gets the configured minimum power needed for operation, in watts.</summary>
        public float MinimumOperatingWatts { get; }

        /// <summary>Gets or sets the requested power, from zero to 1,000,000,000 watts.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The request is nonfinite or outside this range.</exception>
        /// <exception cref="InvalidOperationException">The part cannot change resource controls in its current role or state.</exception>
        [Persist("requestedWatts"), Replicate("requestedWatts")]
        public float RequestedWatts
        {
            get => _requested;
            set => SetControl(ref _requested, ResourceDefinitions.InRange(value, ResourceDefinitions.MaximumWatts, nameof(RequestedWatts)));
        }

        /// <summary>Gets the demand submitted to the solver in the latest step, in watts.</summary>
        [Replicate("effectiveRequestWatts")]
        public float EffectiveRequestWatts { get; private set; }

        /// <summary>Gets the power allocated to this consumer in the latest step, in watts.</summary>
        [Replicate("deliveredWatts")]
        public float DeliveredWatts { get; private set; }

        /// <summary>Gets the supply classification from the latest allocation.</summary>
        [Replicate("supply")]
        public PowerSupply Supply { get; private set; }

        /// <summary>Gets whether the consumer is connected and receives positive power at or above its operating threshold.</summary>
        [Replicate("operational")]
        public bool IsOperational { get; private set; }

        internal void Record(float requested, float watts, float fraction, bool connected)
        {
            var supply = !connected ? PowerSupply.Disconnected : requested == 0 ? PowerSupply.Idle :
                fraction == 0 ? PowerSupply.Unpowered : fraction >= 1 ? PowerSupply.Full : PowerSupply.Partial;
            var operational = connected && watts > 0 && watts >= MinimumOperatingWatts;
            if (EffectiveRequestWatts == requested && DeliveredWatts == watts && Supply == supply && IsOperational == operational)
            {
                return;
            }
            (EffectiveRequestWatts, DeliveredWatts, Supply, IsOperational) = (requested, watts, supply, operational);
            MarkStateDirty();
        }
    }

    /// <summary>Stores energy and exchanges power with a connected network.</summary>
    /// <remarks>
    /// Configure <c>socket</c>, <c>capacityJoules</c>, <c>maximumChargeWatts</c> and <c>maximumDischargeWatts</c> when adding the component.
    /// Capacity must be positive and at most 10^15 joules. The optional <c>enabled</c> flag defaults to true.
    /// </remarks>
    public sealed class PowerStorage : ResourceComponent
    {
        private double _stored;

        internal PowerStorage(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true))
        {
            CapacityJoules = config.Get<double>("capacityJoules");
            if (!double.IsFinite(CapacityJoules) || CapacityJoules <= 0 || CapacityJoules > ResourceDefinitions.MaximumJoules)
            {
                throw new ArgumentOutOfRangeException("capacityJoules", "Capacity must be finite, positive and at most 10^15 J.");
            }
            MaximumChargeWatts = ResourceDefinitions.Rate(config, "maximumChargeWatts");
            MaximumDischargeWatts = ResourceDefinitions.Rate(config, "maximumDischargeWatts");
        }

        /// <summary>Gets the maximum energy this component can store, in joules.</summary>
        public double CapacityJoules { get; }
        /// <summary>Gets the maximum charging rate, in watts.</summary>
        public float MaximumChargeWatts { get; }
        /// <summary>Gets the maximum discharging rate, in watts.</summary>
        public float MaximumDischargeWatts { get; }

        /// <summary>Gets the current stored energy, in joules.</summary>
        [Persist("storedJoules"), Replicate("storedJoules")]
        public double StoredJoules
        {
            get => _stored;
            private set => _stored = double.IsFinite(value) && value >= 0 && value <= CapacityJoules ? value :
                throw new InvalidDataException($"Stored charge {value:R} is outside this battery's capacity {CapacityJoules:R} J.");
        }

        /// <summary>Gets the latest power flow, positive during charging and negative during discharge, in watts.</summary>
        [Replicate("netWatts")]
        public float NetWatts { get; private set; }

        internal double Limit(bool charge, float seconds) => charge
            ? Math.Min(CapacityJoules - StoredJoules, (double)MaximumChargeWatts * seconds)
            : Math.Min(StoredJoules, (double)MaximumDischargeWatts * seconds);

        internal void Record(double energy, float seconds)
        {
            var stored = Math.Clamp(StoredJoules + energy, 0, CapacityJoules);
            var watts = (float)(energy / seconds);
            if (stored == StoredJoules && watts == NetWatts)
            {
                return;
            }
            StoredJoules = stored;
            NetWatts = watts;
            MarkStateDirty();
        }
    }
}
