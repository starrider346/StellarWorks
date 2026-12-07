using StellarWorks.Parts;

namespace StellarWorks.Resources
{
    /// <summary>Publishes a part's custom thrust contribution for each resource step.</summary>
    /// <remarks>Configure <c>maximumNewtons</c> when adding the component and call <see cref="ResourceStep.SetThrust"/> for each step that produces force.</remarks>
    public sealed class ThrustOutput : PartComponent
    {
        internal ThrustOutput(ComponentConfiguration configuration) =>
            MaximumNewtons = ResourceDefinitions.Number(configuration, "maximumNewtons", 1_000_000_000f);

        /// <summary>Gets the configured maximum force the component can contribute, in newtons.</summary>
        public float MaximumNewtons { get; }
        /// <summary>Gets the last submitted thrust magnitude, in newtons.</summary>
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
