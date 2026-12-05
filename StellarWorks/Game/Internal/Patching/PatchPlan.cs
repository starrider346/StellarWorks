using System.Reflection;
using HarmonyLib;

namespace StellarWorks.Game.Internal
{
    internal sealed class PatchPlan
    {
        private readonly Dictionary<MethodInfo, Entry> _entries = new();

        internal IEnumerable<MethodInfo> Targets => _entries.Keys;
        internal int Count => _entries.Values.Sum(entry =>
            (entry.Prefix == null ? 0 : 1) + (entry.Postfix == null ? 0 : 1) +
            (entry.Finalizer == null ? 0 : 1) + (entry.Transpiler == null ? 0 : 1));

        internal void Add(MethodInfo target, Type owner, string? prefix = null,
            string? postfix = null, string? finalizer = null, string? transpiler = null)
        {
            if (target.GetMethodBody() == null)
            {
                throw new InvalidOperationException($"Native target {target} has no managed body.");
            }

            _entries.Add(target, new Entry(Handler(prefix, owner), Handler(postfix, owner),
                Handler(finalizer, owner), Handler(transpiler, owner)));
        }

        internal void Apply(HarmonyLib.Harmony harmony)
        {
            foreach (var (target, entry) in _entries)
            {
                harmony.Patch(target, entry.Prefix, entry.Postfix, entry.Transpiler, entry.Finalizer, null);
                if (HarmonyLib.Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) != true)
                {
                    throw new InvalidOperationException($"Harmony did not report ownership of {target}.");
                }
            }
        }

        private static HarmonyMethod? Handler(string? name, Type owner) =>
            name == null ? null : new HarmonyMethod(AccessTools.DeclaredMethod(owner, name) ??
                throw new MissingMethodException(owner.FullName, name));

        private sealed record Entry(HarmonyMethod? Prefix, HarmonyMethod? Postfix, HarmonyMethod? Finalizer, HarmonyMethod? Transpiler);
    }
}
