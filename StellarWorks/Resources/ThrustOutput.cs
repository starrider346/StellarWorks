using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    public sealed class ThrustOutput : PartComponent
    {
        internal ThrustOutput(ComponentConfiguration configuration) =>
            MaximumNewtons = ResourceDefinitions.Number(configuration, "maximumNewtons", 1_000_000_000f);

        public float MaximumNewtons { get; }
        [Replicate("newtons")]
        public float ForceNewtons { get; private set; }
        internal long Step { get; private set; } = -1;

        internal void Record(long step, float newtons)
        {
            ResourceDefinitions.InRange(newtons, MaximumNewtons, nameof(newtons));
            Step = step;
            if (ForceNewtons == newtons)
            {
                return;
            }
            ForceNewtons = newtons;
            MarkStateDirty();
        }
    }
}
