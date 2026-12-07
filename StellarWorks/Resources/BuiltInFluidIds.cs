using StellarWorks.API;
using StellarWorks.Content;

namespace StellarWorks.Resources
{
    /// <summary>Identifies the gas fluids registered by StellarWorks.</summary>
    public static class BuiltInFluidIds
    {
        /// <summary>The content ID for helium gas.</summary>
        public static readonly ContentId Helium = new("stellarworks", "helium");
        /// <summary>The content ID for nitrogen gas.</summary>
        public static readonly ContentId Nitrogen = new("stellarworks", "nitrogen");
        /// <summary>The content ID for neon gas.</summary>
        public static readonly ContentId Neon = new("stellarworks", "neon");
        /// <summary>The content ID for chlorine gas.</summary>
        public static readonly ContentId Chlorine = new("stellarworks", "chlorine");
        /// <summary>The content ID for argon gas.</summary>
        public static readonly ContentId Argon = new("stellarworks", "argon");
        /// <summary>The content ID for krypton gas.</summary>
        public static readonly ContentId Krypton = new("stellarworks", "krypton");
        /// <summary>The content ID for xenon gas.</summary>
        public static readonly ContentId Xenon = new("stellarworks", "xenon");
        /// <summary>The content ID for radon gas.</summary>
        public static readonly ContentId Radon = new("stellarworks", "radon");

        internal static void Register(ContentRegistry registry)
        {
            AddGas(Helium, "Helium", 0xCC59FF);
            AddGas(Nitrogen, "Nitrogen", 0x6FA6E8);
            AddGas(Neon, "Neon", 0xFF7043);
            AddGas(Chlorine, "Chlorine", 0xA3C84B);
            AddGas(Argon, "Argon", 0x5EC4AF);
            AddGas(Krypton, "Krypton", 0xF0DB5E);
            AddGas(Xenon, "Xenon", 0x808AF4);
            AddGas(Radon, "Radon", 0xB77A43);

            void AddGas(ContentId id, string name, uint tint) =>
                AddFluid(id, name, tint, FluidPhase.Gas);

            void AddFluid(ContentId id, string name, uint tint, FluidPhase phase) =>
                registry.Items.Add(new ItemDefinition(id, name)
                {
                    Phase = phase,
                    Mass = 2f,
                    StackSize = 50,
                    FluidColorRgb = tint
                });
        }
    }
}
