using System.Reflection;
using StellarWorks.Core;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed record NativeIntegrationResult(ModuleResult Module, bool Critical, int Patches);

    internal sealed class NativeIntegrations
    {
        private readonly Framework _framework;
        private readonly Dictionary<MethodInfo, string> _targets = new();
        private readonly List<NativeIntegrationResult> _results = new();

        internal NativeIntegrations(Framework framework) => _framework = framework;

        internal string[] RequiredModules => _results.Where(result => result.Critical).Select(result => result.Module.Id).ToArray();

        internal void Start(string id, bool critical, Action<PatchPlan> describe, params string[] dependencies)
        {
            var patches = 0;
            _framework.Modules.Start(id, () =>
            {
                var plan = new PatchPlan();
                describe(plan);
                foreach (var target in plan.Targets)
                {
                    if (_targets.TryGetValue(target, out var owner))
                    {
                        throw new InvalidOperationException($"Native target {target} is already assigned to '{owner}'. Use its shared hook.");
                    }
                }
                var harmony = new HarmonyLib.Harmony("stellarworks." + id);
                var lifetime = IntegrationTransaction.Start(() => plan.Apply(harmony), harmony.UnpatchSelf);
                foreach (var target in plan.Targets)
                {
                    _targets.Add(target, id);
                }
                patches = plan.Count;
                return lifetime;
            }, dependencies);
            _results.Add(new NativeIntegrationResult(_framework.Modules.Result(id), critical, patches));
        }

        internal void Report()
        {
            var fingerprint = typeof(Ships.TrackedShipServer).Assembly.ManifestModule.ModuleVersionId;
            _framework.Log($"Native compatibility report. Game {Application.version}, Unity {Application.unityVersion}, " +
                $"Ships module {fingerprint:N}, StellarWorks {typeof(Framework).Assembly.GetName().Version}.");
            foreach (var result in _results)
            {
                var module = result.Module;
                var detail = module.Error?.Message ?? module.MissingDependency ?? string.Join(", ", module.Dependencies);
                _framework.Log($"{module.Id} {module.Status} ({(result.Critical ? "critical" : "optional")}, " +
                    $"{result.Patches} patches). {detail}");
            }
        }
    }
}
