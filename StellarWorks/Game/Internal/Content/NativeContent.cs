using System.Reflection;
using Items.Model;
using Research;
using Research.Interface.Values;
using Ships.Interface.Settings;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Game.Assets;
using StellarWorks.Gameplay;
using StellarWorks.Localization;
using StellarWorks.Parts;
using StellarWorks.Resources;
using UnityEngine;
using Object = UnityEngine.Object;
using UnityResources = UnityEngine.Resources;

namespace StellarWorks.Game.Internal
{
    internal sealed class NativeContent
    {
        private static readonly Lazy<(FieldInfo Items, FieldInfo Lookup)> ItemListFields = new(() => (
            PatchTargets.Field(typeof(ItemSettingsList), "items", typeof(ItemSettings[])),
            PatchTargets.Field(typeof(ItemSettingsList), "_dict", typeof(Dictionary<uint, ItemSettings>))));

        private readonly Framework _framework;
        private readonly IconAssets _icons;
        private readonly Dictionary<AssetReference, Texture2D> _textures = new();
        private readonly Dictionary<uint, ItemSettings> _items = new();
        private readonly Dictionary<uint, ItemSettings> _customItems = new();
        private readonly Dictionary<ItemSettingsList, HashSet<ItemSettings>> _itemLists = new(NativeReference<ItemSettingsList>.Instance);
        private readonly HashSet<uint> _stockPartIds = new();
        private readonly Dictionary<ushort, ResearchSettings> _research = new();
        private readonly Dictionary<ushort, ResearchSettings> _customResearch = new();
        private readonly HashSet<ResearchSettingsList> _researchLists = new(NativeReference<ResearchSettingsList>.Instance);
        private readonly HashSet<string> _localizationErrors = new(StringComparer.Ordinal);
        private readonly List<Object> _owned = new();
        private GameObject? _dropTemplates;
        private ResearchNetworkedState? _researchState;
        private ILookup<ContentId, ContentId>? _recipeRequirements;
        private bool _itemsBound;

        internal NativeContent(Framework framework) => (_framework, _icons) = (framework, new IconAssets(framework.Paths));

        internal static void ValidateItemListFields() => _ = ItemListFields.Value;

        internal RegistryMappings Mappings { get; private set; } = new(Array.Empty<RegistryMapping>());
        internal IReadOnlyDictionary<ContentId, CategoryDefinition> BuildCategories => _framework.Content.BuildCategories.View;
        internal IReadOnlyDictionary<ContentId, RecipeDefinition> Recipes => _framework.Content.Recipes.View;
        internal bool HasCustomResearch => _customResearch.Count != 0;

        internal PartSettings? StockPart(ushort id) => _stockPartIds.Contains(id)
            ? UnityResources.FindObjectsOfTypeAll<PartSettings>().FirstOrDefault(settings => settings != null && settings.id == id && settings.part != null)
            : null;

        internal object Manifest() => _framework.Content.Describe(reference => _icons.Load(reference)?.Digest);

        internal void Bind(IReadOnlyList<RegistryMapping> saved, bool fromServer)
        {
            var registered = _framework.Content;
            var lists = UnityResources.FindObjectsOfTypeAll<ResearchSettingsList>();
            var stockItems = UnityResources.FindObjectsOfTypeAll<ItemSettings>().Where(item => item != null)
                .GroupBy(item => item.id).ToDictionary(group => group.Key, group => group.First());
            var stockResearch = lists.SelectMany(list => list.list).Where(settings => settings != null)
                .GroupBy(settings => settings.id).ToDictionary(group => group.Key, group => group.First());
            _stockPartIds.UnionWith(UnityResources.FindObjectsOfTypeAll<PartSettings>()
                .Where(settings => settings != null).Select(settings => (uint)settings.id));
            _framework.Content.ValidateReferences(_framework.Parts,
                number => stockItems.TryGetValue(number, out var item) && !item.isFluid,
                number => stockItems.TryGetValue(number, out var item) && item.isFluid,
                stockResearch.ContainsKey);
            ContentPatches.ValidateStockTabs(_framework.Parts.Definitions.Values);
            _recipeRequirements = registered.Research.View.Values.SelectMany(tech =>
                tech.UnlocksRecipes.Select(recipe => (Recipe: recipe, Technology: tech.Id)))
                .ToLookup(link => link.Recipe, link => link.Technology);

            var parts = RegistryMappings.Allocate(RegistryKind.Part, _framework.Parts.Definitions.Keys, _stockPartIds, saved, fromServer);
            var items = RegistryMappings.Allocate(RegistryKind.Item, registered.Items.View.Keys, stockItems.Keys, saved, fromServer);
            var research = RegistryMappings.Allocate(RegistryKind.Research, registered.Research.View.Keys,
                stockResearch.Keys.Select(id => (uint)id), saved, fromServer);
            Mappings = new RegistryMappings(parts.Concat(items).Concat(research));

            foreach (var (id, setting) in stockItems)
            {
                _items.Add(id, setting);
            }
            foreach (var (id, setting) in stockResearch)
            {
                _research.Add(id, setting);
            }
            foreach (var definition in registered.Items.View.Values)
            {
                BuildItem(definition);
            }
            foreach (var definition in registered.BuildCategories.View.Values)
            {
                _ = Texture(definition.Icon);
            }
            foreach (var definition in registered.ResearchCategories.View.Values)
            {
                _ = Texture(definition.Icon);
            }
            foreach (var definition in registered.Research.View.Values)
            {
                _ = Texture(definition.Icon);
                _ = Texture(definition.NodeStyle?.Icon);
            }
            BuildResearch(registered, stockResearch.Values, lists);

            _itemsBound = true;
            if (_customItems.Count != 0)
            {
                foreach (var list in UnityResources.FindObjectsOfTypeAll<ItemSettingsList>())
                {
                    IncludeItems(list);
                }
            }
        }

        private void BuildItem(ItemDefinition definition)
        {
            var settings = Create<ItemSettings>(definition.Id);
            settings.id = Mappings.Number(RegistryKind.Item, definition.Id);
            settings.itemName = Localized(definition.Id.Owner, definition.NameKey, definition.Name);
            settings.mass = definition.Mass;
            settings.maxStackSize = definition.StackSize;
            settings.icon = Texture(definition.Icon);
            settings.isFluid = definition.Phase.HasValue;
            settings.isGas = definition.Phase == FluidPhase.Gas;
            var rgb = definition.FluidColorRgb;
            settings.fluidColor = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
            settings.itemObject = DropTemplate(definition.Id);
            _customItems.Add(settings.id, settings);
            _items.Add(settings.id, settings);
        }

        internal void IncludeItems(ItemSettingsList list)
        {
            if (!_itemsBound || _customItems.Count == 0 || list == null || _itemLists.ContainsKey(list))
            {
                return;
            }

            var (items, lookup) = ItemListFields.Value;
            var current = (ItemSettings[]?)items.GetValue(list) ?? Array.Empty<ItemSettings>();
            var included = new HashSet<uint>();
            foreach (var setting in current)
            {
                if (setting == null || !_customItems.TryGetValue(setting.id, out var custom))
                {
                    continue;
                }
                if (!ReferenceEquals(setting, custom))
                {
                    throw new InvalidDataException($"Native item ID {setting.id} is occupied in settings list '{list.name}'.");
                }
                included.Add(setting.id);
            }

            var additions = _customItems.Values.Where(setting => !included.Contains(setting.id)).ToArray();
            _itemLists.Add(list, new HashSet<ItemSettings>(additions, NativeReference<ItemSettings>.Instance));
            if (additions.Length == 0)
            {
                return;
            }
            items.SetValue(list, current.Concat(additions).ToArray());
            lookup.SetValue(list, null);
        }

        private GameObject DropTemplate(ContentId id)
        {
            if (_dropTemplates == null)
            {
                _dropTemplates = new GameObject("StellarWorks item templates") { hideFlags = HideFlags.HideAndDontSave };
                Object.DontDestroyOnLoad(_dropTemplates);
                _dropTemplates.SetActive(false);
                _owned.Add(_dropTemplates);
            }
            var root = new GameObject(id.ToString()) { hideFlags = HideFlags.HideAndDontSave };
            root.transform.SetParent(_dropTemplates.transform, false);
            var visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visual.transform.SetParent(root.transform, false);
            visual.transform.localScale = new Vector3(.24f, .10f, .16f);
            return root;
        }

        private void BuildResearch(ContentRegistry registered, IEnumerable<ResearchSettings> stock, ResearchSettingsList[] lists)
        {
            var technologies = registered.Research.View.Values;
            if (technologies.Count() == 0)
            {
                return;
            }
            foreach (var definition in technologies)
            {
                var setting = Create<ResearchSettings>(definition.Id);
                setting.id = checked((ushort)Mappings.Number(RegistryKind.Research, definition.Id));
                setting.techName = Localized(definition.Id.Owner, definition.NameKey, definition.Name);
                setting.availableInDemo = true;
                setting.unlockedParts = Array.Empty<PartSettings>();
                setting.unlockedFeatures = Array.Empty<Research.Interface.Model.ResearchUnlockableFeature>();
                setting.unlockedGuideEntriesIds = Array.Empty<uint>();
                setting.resourceCost = definition.Costs.Select(Cost).ToArray();
                _customResearch.Add(setting.id, setting);
                _research.Add(setting.id, setting);
            }
            foreach (var definition in technologies)
            {
                Research(definition.Id).requirements = definition.Prerequisites.Select(Research).ToArray();
            }

            RelayoutResearch(stock);
            foreach (var list in lists)
            {
                IncludeResearch(list);
            }
        }

        internal void RelayoutResearch(IEnumerable<ResearchSettings> source)
        {
            if (!HasCustomResearch)
            {
                return;
            }
            var existing = source.Where(setting => setting != null && !_customResearch.ContainsKey(setting.id)).ToArray();
            var fixedNodes = existing.ToDictionary(setting => "native:" + setting.id,
                setting => new GridPoint(setting.positionInTechTree.x, setting.positionInTechTree.y), StringComparer.Ordinal);
            var layout = ResearchLayout.Arrange(_framework.Content.Research.View.Values.Select(definition => new LayoutNode
            {
                Key = definition.Id.ToString(),
                Group = definition.Category?.ToString() ?? "",
                Order = definition.Category is { } category ? _framework.Content.ResearchCategories.View[category].Order : 0,
                Parents = definition.Prerequisites.Select(id => id.ToString()).ToArray()
            }).Concat(existing.Select(setting => new LayoutNode
            {
                Key = "native:" + setting.id,
                Parents = (setting.requirements ?? Array.Empty<ResearchSettings>())
                    .Where(parent => parent != null).Select(parent => "native:" + parent.id).ToArray()
            })), fixedNodes);
            foreach (var (key, point) in layout)
            {
                Research(ContentId.Parse(key)).positionInTechTree = new Vector2Int(point.X, point.Y);
            }
        }

        internal void LinkParts(IEnumerable<NativePart> parts)
        {
            var unlocks = parts.SelectMany(part => part.Research.Where(tech => _customResearch.ContainsKey(tech.id))
                .Select(tech => (Id: tech.id, part.Settings))).ToLookup(pair => pair.Id, pair => pair.Settings);
            foreach (var (number, setting) in _customResearch)
            {
                setting.unlockedParts = unlocks[number].OrderBy(part => part.id).ToArray();
            }
        }

        internal IEnumerable<ResearchSettings> Requirements(PartDefinition part) =>
            part.Research.Concat(_framework.Content.Research.View.Values.Where(tech => tech.UnlocksParts.Contains(part.Id)).Select(tech => tech.Id))
                .Distinct().OrderBy(id => id).Select(Research);

        internal void IncludeResearch(ResearchSettingsList list)
        {
            if (list == null || _customResearch.Count == 0 || !_researchLists.Add(list))
            {
                return;
            }
            foreach (var setting in _customResearch.Values)
            {
                if (list.list.Any(item => item != null && item.id == setting.id))
                {
                    throw new InvalidDataException($"Native research ID {setting.id} is occupied in a settings list.");
                }
                list.list.Add(setting);
            }
        }

        internal ItemInstance Cost(ItemCost cost) => new(Item(cost.Item), cost.Quantity);

        internal ItemSettings Item(ContentId id) =>
            TryItem(id) ??
                throw new InvalidDataException($"Unknown item '{id}' in this StellarDrive installation.");

        internal ItemSettings? TryItem(ContentId id) =>
            Mappings.TryNumber(RegistryKind.Item, id, out var number) && _items.TryGetValue(number, out var item) ? item : null;

        internal int SolidStackLimit(ContentId id) =>
            Mappings.TryNumber(RegistryKind.Item, id, out var number) && _items.TryGetValue(number, out var setting) && !setting.isFluid
                ? setting.maxStackSize : 0;

        internal uint FluidNumber(ContentId id)
        {
            var item = Item(id);
            if (!item.isFluid)
            {
                throw new InvalidDataException($"Item '{id}' is not a native fluid.");
            }
            return item.id;
        }

        internal FluidContents FluidReading(uint number, float quantity)
        {
            if (quantity <= 0 || number == 0)
            {
                return default;
            }
            return new FluidContents(number, quantity)
                { RegisteredFluid = Mappings.TryIdentity(RegistryKind.Item, number, out var id) ? id : null };
        }

        internal ResearchSettings Research(ContentId id) =>
            _research.TryGetValue(checked((ushort)Mappings.Number(RegistryKind.Research, id)), out var tech) ? tech :
                throw new InvalidDataException($"Unknown research '{id}' in this StellarDrive installation.");

        internal bool TryCustomItem(uint number, out ItemSettings settings) => _customItems.TryGetValue(number, out settings!);
        internal bool TryCustomResearch(ushort number, out ResearchSettings settings) => _customResearch.TryGetValue(number, out settings!);
        internal bool TryResearchDefinition(ushort number, out ResearchDefinition definition) =>
            _framework.Content.Research.View.TryGetValue(Mappings.Identity(RegistryKind.Research, number), out definition!);

        internal bool IsRecipeUnlocked(ContentId recipe) =>
            _recipeRequirements is { } requirements && requirements[recipe].All(tech => IsResearched(tech) == true);

        internal string RecipeTitle(RecipeDefinition recipe) => Localized(recipe.Id.Owner, recipe.NameKey, recipe.Name);

        internal string[] RecipeUnlockNames(ResearchDefinition? technology) => technology == null
            ? Array.Empty<string>()
            : technology.UnlocksRecipes.Select(id => RecipeTitle(Recipes[id])).ToArray();

        internal CategoryDefinition? ResearchCategory(ContentId? id) =>
            id is { } category && _framework.Content.ResearchCategories.View.TryGetValue(category, out var definition) ? definition : null;

        internal ContentId ResearchIdentity(ushort number) => Mappings.Identity(RegistryKind.Research, number);

        internal string? ResearchSourceName(string owner) => owner == "native" ? "StellarDrive" :
            _framework.Mods.FirstOrDefault(mod => mod.Id == owner)?.DisplayName;

        internal bool TryPartNumber(ContentId id, out ushort partNumber)
        {
            partNumber = 0;
            if (!Mappings.TryNumber(RegistryKind.Part, id, out var number) ||
                !(id.Owner == "native" ? _stockPartIds.Contains(number) : _framework.Parts.Definitions.ContainsKey(id)))
            {
                return false;
            }
            partNumber = (ushort)number;
            return true;
        }

        internal void Open(WorldView world)
        {
            world.NativeStackLimit = SolidStackLimit;
            world.ResearchState = IsResearched;
        }

        private bool? IsResearched(ContentId id)
        {
            if (!Mappings.TryNumber(RegistryKind.Research, id, out var number) || !_research.ContainsKey((ushort)number))
            {
                return null;
            }
            if (_researchState == null)
            {
                _researchState = Object.FindFirstObjectByType<ResearchNetworkedState>();
            }
            return _researchState == null ? null : _researchState.IsResearched((ushort)number);
        }

        internal Texture2D? Texture(AssetReference? reference)
        {
            if (reference == null)
            {
                return null;
            }
            if (_textures.TryGetValue(reference, out var texture))
            {
                return texture;
            }
            var asset = _icons.Load(reference)!;
            texture = UnityModels.ReadTexture(asset.Bytes, reference.ToString(), linear: false);
            _textures.Add(reference, texture);
            _owned.Add(texture);
            return texture;
        }

        internal string ResearchTitle(ResearchDefinition definition)
        {
            var name = Localized(definition.Id.Owner, definition.NameKey, definition.Name);
            return definition.Category is { } category && _framework.Content.ResearchCategories.View.TryGetValue(category, out var group)
                ? $"{Localized(group.Id.Owner, group.NameKey, group.Name)} / {name}" : name;
        }

        internal Texture2D? ResearchIcon(ResearchDefinition definition) => Texture(definition.Icon ??
            (definition.Category is { } category ? _framework.Content.ResearchCategories.View[category].Icon : null));

        internal string Localized(string owner, string? key, string fallback)
        {
            if (key == null)
            {
                return fallback;
            }
            var split = key.IndexOf('/');
            if (split < 0)
            {
                return _framework.Localization.Resolve(new LocalizedText(fallback, new ContentId(owner, key)));
            }
            if (split == 0 || split == key.Length - 1)
            {
                return fallback;
            }
            try
            {
                var table = UnityEngine.Localization.Settings.LocalizationSettings.StringDatabase.GetTable(key.Substring(0, split), null);
                var value = table?.GetEntry(key.Substring(split + 1))?.GetLocalizedString();
                return string.IsNullOrWhiteSpace(value) ? fallback : value;
            }
            catch (Exception error)
            {
                if (_localizationErrors.Add(key))
                {
                    _framework.Log($"Native localization '{key}' is unavailable. {error.Message}");
                }
                return fallback;
            }
        }

        internal void RefreshPresentation()
        {
            foreach (var definition in _framework.Content.Items.View.Values)
            {
                if (TryItem(definition.Id) is { } item)
                {
                    item.itemName = Localized(definition.Id.Owner, definition.NameKey, definition.Name);
                }
            }
            foreach (var definition in _framework.Content.Research.View.Values)
            {
                if (Mappings.TryNumber(RegistryKind.Research, definition.Id, out var number) &&
                _customResearch.TryGetValue((ushort)number, out var technology))
                {
                    technology.techName = Localized(definition.Id.Owner, definition.NameKey, definition.Name);
                }
            }
        }

        private T Create<T>(ContentId id) where T : ScriptableObject
        {
            var result = ScriptableObject.CreateInstance<T>();
            result.hideFlags = HideFlags.HideAndDontSave;
            result.name = id.ToString();
            _owned.Add(result);
            return result;
        }

        internal void Clear()
        {
            _itemsBound = false;
            foreach (var (list, additions) in _itemLists)
            {
                if (list == null || additions.Count == 0)
                {
                    continue;
                }
                var (items, lookup) = ItemListFields.Value;
                if (items.GetValue(list) is not ItemSettings[] current)
                {
                    continue;
                }
                var remaining = current.Where(setting => !additions.Contains(setting)).ToArray();
                if (remaining.Length == current.Length)
                {
                    continue;
                }
                items.SetValue(list, remaining);
                lookup.SetValue(list, null);
            }
            _itemLists.Clear();
            foreach (var list in _researchLists)
            {
                if (list != null)
                {
                    list.list.RemoveAll(setting => setting != null &&
                _customResearch.TryGetValue(setting.id, out var managed) && ReferenceEquals(managed, setting));
                }
            }
            _researchLists.Clear();
            _researchState = null;
            _recipeRequirements = null;
            foreach (var asset in _owned)
            {
                Object.DestroyImmediate(asset);
            }
            _owned.Clear();
            _dropTemplates = null;
            _textures.Clear();
            _items.Clear();
            _customItems.Clear();
            _stockPartIds.Clear();
            _research.Clear();
            _customResearch.Clear();
            Mappings = new RegistryMappings(Array.Empty<RegistryMapping>());
        }
    }
}
