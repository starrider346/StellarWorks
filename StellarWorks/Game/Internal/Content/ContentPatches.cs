using System.Reflection;
using Research;
using Research.Interface.Values;
using Ships.Cables;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Model.Placement;
using Ships.Interface.Services;
using Ships.Interface.Settings;
using Ships.Parts.Common.Model;
using Ships.Physics.Collision;
using Ships.Services;
using Ships.Visuals;
using StellarWorks.API;
using StellarWorks.Content;
using UI.BuildMenu;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed class ContentPatches
    {
        private static FieldInfo _stockTabs = null!;
        private readonly NativePartFactory _factory;
        private readonly HashSet<Dictionary<ushort, PartSettings>> _providers = new();

        internal ContentPatches(NativePartFactory factory) => _factory = factory;

        internal void Describe(PatchPlan plan)
        {
            var owner = typeof(ContentPatches);
            PatchTargets.Field(typeof(PartSettingsProvider), "_partsDict", typeof(Dictionary<ushort, PartSettings>));
            _stockTabs = PatchTargets.Field(typeof(BuildMenu), "tabsConfig", typeof(BuildMenuTabConfig[]));
            PatchTargets.Field(typeof(ShipStatefulColliders), "_statefulParts", typeof(Dictionary<ushort, GameObject>));
            PatchTargets.Field(typeof(ShipPartInstancer), "hullPhysicsMaterial", typeof(PhysicsMaterial));
            plan.Add(PatchTargets.Method(typeof(PartSettingsProvider), "EnsureDictIsCached", typeof(void)),
                owner, postfix: nameof(ProviderCached));
            plan.Add(PatchTargets.Method(typeof(BuildMenu), "Start", typeof(void)), owner, prefix: nameof(BuildTabs));
            plan.Add(PatchTargets.Method(typeof(TabButton), "Setup", typeof(void), typeof(string), typeof(Texture)),
                owner, prefix: nameof(CategoryTitle));
            plan.Add(PatchTargets.Method(typeof(ResearchSettingsList), "GetTechsRequiredForPart", typeof(ResearchSettings[]), typeof(ushort)),
                owner, postfix: nameof(ResearchRequired));
            plan.Add(PatchTargets.Method(typeof(ResearchClientProxy), "IsPartUnlocked", typeof(bool), typeof(PartSettings)),
                owner, prefix: nameof(ClientUnlocked));
            plan.Add(PatchTargets.Method(typeof(ShipPartInstancer), "InstantiatePartVisuals",
                typeof(GameObject), typeof(PartSettings), typeof(Transform)), owner, postfix: nameof(ShowInstance));
            plan.Add(PatchTargets.Method(typeof(ShipPartInstancer), "InstantiatePartPreview",
                typeof(GameObject), typeof(PartSettings), typeof(Transform)), owner, postfix: nameof(ShowInstance));
            plan.Add(PatchTargets.Method(typeof(ShipPartInstancer), "InstantiateBoundsCollider",
                typeof(Transform), typeof(PartSettings), typeof(Transform)), owner, prefix: nameof(ConfigurePhysics));
            plan.Add(PatchTargets.Method(typeof(ShipStatefulColliders), "AddStatefulPart", typeof(void), typeof(StatefulPart)),
                owner, postfix: nameof(IdentifyColliders));
            plan.Add(PatchTargets.Method(typeof(ConnectionsTracker), "GetSocketPosition", typeof(Vector3),
                typeof(IPartPlacement), typeof(SocketObject)), owner, prefix: nameof(SocketPosition));
            plan.Add(PatchTargets.Method(typeof(ShipPartsThumbnailRuntimeCache), "GetSmallThumbnail",
                typeof(Texture2D), typeof(ushort)), owner, prefix: nameof(Thumbnail));
            plan.Add(PatchTargets.Method(typeof(ShipPartsThumbnailRuntimeCache), "GetLargeThumbnail",
                typeof(Texture2D), typeof(ushort)), owner, prefix: nameof(Thumbnail));
        }

        internal void Clear()
        {
            foreach (var dictionary in _providers)
            {
                foreach (var pair in _factory.Settings)
                {
                    if (dictionary.TryGetValue(pair.Key, out var existing) && ReferenceEquals(existing, pair.Value.Settings))
                    {
                        dictionary.Remove(pair.Key);
                    }
                }
            }
            _providers.Clear();
        }

        private static ContentPatches? Current => GameBootstrap.Current?.Content;

        internal static void ValidateStockTabs(IEnumerable<StellarWorks.Parts.PartDefinition> parts)
        {
            var requested = parts.Select(part => part.Category)
                .Where(category => ContentRegistry.TryStockTab(category, out _)).Distinct().ToArray();
            if (requested.Length == 0)
            {
                return;
            }
            var configuration = UnityEngine.Resources.FindObjectsOfTypeAll<BuildMenu>()
                .Select(menu => _stockTabs.GetValue(menu) as BuildMenuTabConfig[])
                .Where(tabs => tabs != null).ToArray();
            foreach (var category in requested)
            {
                ContentRegistry.TryStockTab(category, out var index);
                if (!configuration.Any(tabs => tabs!.Length > index))
                {
                    throw new InvalidDataException($"Native build tab '{category}' is unavailable in this installation.");
                }
            }
        }

        private static void ProviderCached(Dictionary<ushort, PartSettings> ____partsDict)
        {
            if (Current is not { } current)
            {
                return;
            }
            if (current._providers.Add(____partsDict))
            {
                current.AddSettings(____partsDict);
            }
        }

        internal void Refresh()
        {
            foreach (var provider in _providers)
            {
                AddSettings(provider);
            }
        }

        private void AddSettings(Dictionary<ushort, PartSettings> dictionary)
        {
            foreach (var pair in _factory.Settings)
            {
                if (dictionary.TryGetValue(pair.Key, out var existing) && !ReferenceEquals(existing, pair.Value.Settings))
                {
                    throw new InvalidDataException($"Native part settings ID {pair.Key} is occupied.");
                }
                dictionary[pair.Key] = pair.Value.Settings;
            }
        }

        private static void BuildTabs(ref BuildMenuTabConfig[] ___tabsConfig)
        {
            if (Current is not { } current || current._factory.Settings.Count == 0)
            {
                return;
            }
            var categories = current._factory.Content.BuildCategories;
            var tabs = ___tabsConfig.Where(tab => !TryCategory(categories, tab.name, out _)).ToList();
            var stockCount = tabs.Count;
            foreach (var group in current._factory.Settings.Values.GroupBy(part => part.Definition.Category)
                         .OrderBy(group => categories.TryGetValue(group.Key, out var category) ? category.Order : 0).ThenBy(group => group.Key))
            {
                var category = group.Key;
                var parts = group.OrderBy(part => part.Definition.Id).Select(part => part.Settings).ToArray();
                var rows = Enumerable.Range(0, (parts.Length + 6) / 7).Select(index =>
                    new BuildMenuTabConfig.BuildMenuRow { parts = parts.Skip(index * 7).Take(7).ToArray() }).ToArray();
                if (ContentRegistry.TryStockTab(category, out var stock))
                {
                    if (stock >= stockCount)
                    {
                        GameBootstrap.Current?.FailWorld($"Native build tab '{category}' is unavailable in this version.");
                        return;
                    }
                    var original = tabs[stock];
                    tabs[stock] = new BuildMenuTabConfig
                        { name = original.name, icon = original.icon, rows = original.rows.Concat(rows).ToArray() };
                }
                else
                {
                    tabs.Add(new BuildMenuTabConfig
                    {
                        name = category.ToString(), rows = rows,
                        icon = current._factory.Content.Texture(categories[category].Icon) ?? tabs.FirstOrDefault()?.icon
                    });
                }
            }

            ___tabsConfig = tabs.ToArray();
        }

        private static void CategoryTitle(ref string __0)
        {
            if (Current is { } current && TryCategory(current._factory.Content.BuildCategories, __0, out var category))
            {
                __0 = current._factory.Content.Localized(category.Id.Owner, category.NameKey, category.Name);
            }
        }

        private static bool TryCategory(IReadOnlyDictionary<ContentId, CategoryDefinition> categories, string key, out CategoryDefinition category)
        {
            foreach (var pair in categories)
            {
                if (pair.Key.ToString() != key)
                {
                    continue;
                }
                category = pair.Value;
                return true;
            }
            category = null!;
            return false;
        }

        private static void ResearchRequired(ushort __0, ref ResearchSettings[] __result)
        {
            if (Current?._factory.Settings.TryGetValue(__0, out var part) == true)
            {
                __result = part.Research;
            }
        }

        private static bool ClientUnlocked(ResearchClientProxy __instance, PartSettings __0, ref bool __result)
        {
            if (Current?._factory.TryGet(__0, out var part) != true)
            {
                return true;
            }
            __result = part.Research.All(research => __instance.IsResearched(research.id));
            return false;
        }

        private static void ShowInstance(PartSettings __0, GameObject __result)
        {
            if (Current?._factory.TryGet(__0, out _) != true)
            {
                return;
            }
            foreach (var renderer in __result.GetComponentsInChildren<Renderer>(includeInactive: true))
            {
                renderer.forceRenderingOff = false;
            }
        }

        private static bool ConfigurePhysics(PartSettings __0, Transform __1, ref Transform __result, PhysicsMaterial ___hullPhysicsMaterial)
        {
            if (Current?._factory.TryGet(__0, out var part) != true || part.Definition.NativeModelPartId.HasValue)
            {
                return true;
            }
            __result = NativePartFactory.BuildColliders(part, __1, ___hullPhysicsMaterial);
            return false;
        }

        private static void IdentifyColliders(StatefulPart __0, Dictionary<ushort, GameObject> ____statefulParts)
        {
            if (Current?._factory.TryGet(__0.Settings, out var part) != true || part.Definition.NativeModelPartId.HasValue ||
                !____statefulParts.TryGetValue(__0.Id, out var root))
            {
                return;
            }
            foreach (var collider in root.GetComponentsInChildren<BoxCollider>())
            {
                (collider.GetComponent<ShipPartIdentifier>() ?? collider.gameObject.AddComponent<ShipPartIdentifier>()).Id = __0.Id;
            }
        }

        private static bool SocketPosition(IPartPlacement __0, SocketObject __1, ref Vector3 __result)
        {
            if (Current?._factory.TrySocketPosition(__1, out var local) != true)
            {
                return true;
            }
            __result = __0.LocalPosition + __0.Rotation * local;
            return false;
        }

        private static bool Thumbnail(ushort __0, ref Texture2D __result)
        {
            if (Current?._factory.Settings.TryGetValue(__0, out var part) != true || part.Icon == null)
            {
                return true;
            }
            __result = part.Icon;
            return false;
        }
    }
}
