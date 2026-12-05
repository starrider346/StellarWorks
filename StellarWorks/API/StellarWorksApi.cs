using System.Reflection;
using System.Runtime.CompilerServices;
using MelonLoader;
using StellarWorks.Core;

namespace StellarWorks.API
{
    public static class StellarWorksApi
    {
        private static Framework? _framework;
        public static bool IsAvailable => _framework != null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static ModContext RegisterMod(string id) =>
            Register(id, null, Assembly.GetCallingAssembly());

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
