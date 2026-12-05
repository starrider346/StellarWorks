using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public sealed class PowerProducer : ResourceComponent
    {
        private float _limit;

        internal PowerProducer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true))
        {
            MaximumOutputWatts = ResourceDefinitions.Rate(config, "maximumOutputWatts");
            _limit = MaximumOutputWatts;
        }

        public float MaximumOutputWatts { get; }

        [Persist("outputLimitWatts"), Replicate("outputLimitWatts")]
        public float OutputLimitWatts
        {
            get => _limit;
            set => SetControl(ref _limit, ResourceDefinitions.InRange(value, MaximumOutputWatts, nameof(OutputLimitWatts)));
        }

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

    public enum PowerSupply { Disconnected, Idle, Unpowered, Partial, Full }

    public sealed class PowerConsumer : ResourceComponent
    {
        private float _requested;

        internal PowerConsumer(ComponentConfiguration config) : base(ResourceDefinitions.Socket(config), config.Get("enabled", true))
        {
            _requested = ResourceDefinitions.Rate(config, "requestedWatts");
            MinimumOperatingWatts = ResourceDefinitions.InRange(config.Get("minimumOperatingWatts", _requested), _requested,
                "minimumOperatingWatts");
        }

        public float MinimumOperatingWatts { get; }

        [Persist("requestedWatts"), Replicate("requestedWatts")]
        public float RequestedWatts
        {
            get => _requested;
            set => SetControl(ref _requested, ResourceDefinitions.InRange(value, ResourceDefinitions.MaximumWatts, nameof(RequestedWatts)));
        }

        [Replicate("effectiveRequestWatts")]
        public float EffectiveRequestWatts { get; private set; }

        [Replicate("deliveredWatts")]
        public float DeliveredWatts { get; private set; }

        [Replicate("supply")]
        public PowerSupply Supply { get; private set; }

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

        public double CapacityJoules { get; }
        public float MaximumChargeWatts { get; }
        public float MaximumDischargeWatts { get; }

        [Persist("storedJoules"), Replicate("storedJoules")]
        public double StoredJoules
        {
            get => _stored;
            private set => _stored = double.IsFinite(value) && value >= 0 && value <= CapacityJoules ? value :
                throw new InvalidDataException($"Stored charge {value:R} is outside this battery's capacity {CapacityJoules:R} J.");
        }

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
