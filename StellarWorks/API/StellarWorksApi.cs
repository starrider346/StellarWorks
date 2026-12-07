using System.Reflection;
using System.Runtime.CompilerServices;
using MelonLoader;
using StellarWorks.Core;

namespace StellarWorks.API
{
    /// <summary>Provides the entry point for integrating a mod with StellarWorks.</summary>
    public static class StellarWorksApi
    {
        private static Framework? _framework;
        /// <summary>Gets whether the StellarWorks framework has initialized.</summary>
        public static bool IsAvailable => _framework != null;

        /// <summary>Registers a mod namespace whose assets are loaded from disk.</summary>
        /// <param name="id">A unique namespace that meets the segment rules of <see cref="ContentId"/>.</param>
        /// <returns>The context for registering content and accessing services for this mod.</returns>
        /// <remarks>Call once on the game thread during <c>OnInitializeMelon</c>. Place files under <c>Mods/StellarWorks/&lt;id&gt;/</c>.</remarks>
        /// <exception cref="ArgumentException"><paramref name="id"/> is invalid.</exception>
        /// <exception cref="InvalidOperationException">Registration is unavailable or closed, the namespace is reserved or in use, or the call is on a different thread.</exception>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static ModContext RegisterMod(string id) =>
            Register(id, null, Assembly.GetCallingAssembly());

        /// <summary>Registers a mod namespace whose assets are embedded in an assembly.</summary>
        /// <param name="id">A unique namespace that meets the segment rules of <see cref="ContentId"/>.</param>
        /// <param name="assetAssembly">The assembly containing resources named <c>StellarWorks.Assets/&lt;path&gt;</c>.</param>
        /// <returns>The context for registering content and accessing services for this mod.</returns>
        /// <remarks>Call once on the game thread during <c>OnInitializeMelon</c>.</remarks>
        /// <exception cref="ArgumentNullException"><paramref name="assetAssembly"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="id"/> is invalid.</exception>
        /// <exception cref="InvalidOperationException">Registration is unavailable or closed, the namespace is reserved or in use, or the call is on a different thread.</exception>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static ModContext RegisterMod(string id, Assembly assetAssembly) =>
            Register(id, assetAssembly ?? throw new ArgumentNullException(nameof(assetAssembly)), Assembly.GetCallingAssembly());

        private static ModContext Register(string id, Assembly? assetAssembly, Assembly caller)
        {
            var mod = (_framework ?? throw new InvalidOperationException("StellarWorks has not initialized.")).Register(id, assetAssembly);
            mod.DisplayName = caller.GetCustomAttribute<MelonInfoAttribute>()?.Name
                ?? assetAssembly?.GetCustomAttribute<MelonInfoAttribute>()?.Name;
            return mod;
        }

        internal static void Install(Framework framework) => _framework = framework;
        internal static void Uninstall() => _framework = null;
    }
}
