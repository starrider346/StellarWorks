using System.Collections.ObjectModel;
using System.Globalization;
using Newtonsoft.Json.Linq;
using StellarWorks.Core;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Parts;
using StellarWorks.Resources;

namespace StellarWorks.Content
{
    /// <summary>Provides read-only views of the framework's registered content.</summary>
    public sealed class ContentRegistryView
    {
        private readonly ContentRegistry _registry;
        private readonly PartRegistry _parts;

        internal ContentRegistryView(ContentRegistry registry, PartRegistry parts) => (_registry, _parts) = (registry, parts);

        /// <summary>Gets registered part definitions by content ID.</summary>
        public IReadOnlyDictionary<ContentId, PartDefinition> Parts => _parts.Inspection;
        /// <summary>Gets registered item definitions, including fluids, by content ID.</summary>
        public IReadOnlyDictionary<ContentId, ItemDefinition> Items => _registry.Items.View;
        /// <summary>Enumerates the registered item definitions that have a fluid phase.</summary>
        public IEnumerable<ItemDefinition> Fluids => _registry.Items.View.Values.Where(item => item.Phase.HasValue);
        /// <summary>Gets registered crafting recipes by content ID.</summary>
        public IReadOnlyDictionary<ContentId, RecipeDefinition> Recipes => _registry.Recipes.View;
        /// <summary>Gets the IDs of registered part component types.</summary>
        public IReadOnlyList<ContentId> Components => _parts.Components.Ids;
        /// <summary>Gets registered technologies by content ID.</summary>
        public IReadOnlyDictionary<ContentId, ResearchDefinition> Research => _registry.Research.View;
        /// <summary>Gets registered build menu categories by content ID.</summary>
        public IReadOnlyDictionary<ContentId, CategoryDefinition> BuildCategories => _registry.BuildCategories.View;
        /// <summary>Gets registered research categories by content ID.</summary>
        public IReadOnlyDictionary<ContentId, CategoryDefinition> ResearchCategories => _registry.ResearchCategories.View;

        /// <summary>Enumerates all registered items, including fluids, that have the given tag.</summary>
        /// <param name="tag">The tag to match using a case-sensitive ordinal comparison.</param>
        /// <returns>The matching item definitions in content ID order.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="tag"/> is <see langword="null"/>.</exception>
        public IEnumerable<ItemDefinition> GetItemsWithTag(string tag)
        {
            if (tag == null)
            {
                throw new ArgumentNullException(nameof(tag));
            }
            return Items.Values.Where(item => item.Tags.Contains(tag, StringComparer.Ordinal));
        }

        /// <summary>Gets the tags for a registered item or fluid.</summary>
        /// <param name="id">The item's content ID.</param>
        /// <returns>A read-only list of tags, or an empty list if the item is untagged or unregistered.</returns>
        public IReadOnlyList<string> GetItemTags(ContentId id) =>
            Items.TryGetValue(id, out var item) ? item.Tags : Array.Empty<string>();
    }

    /// <summary>Registers content definitions for a single mod namespace.</summary>
    /// <typeparam name="T">The type of definition accepted by the registry.</typeparam>
    public sealed class ContentRegistration<T> where T : class, IContentDefinition
    {
        private readonly string _owner;
        private readonly DefinitionRegistry<T> _registry;
        private readonly Predicate<T>? _accept;

        internal ContentRegistration(string owner, DefinitionRegistry<T> registry,
            Predicate<T>? accept = null) =>
            (_owner, _registry, _accept) = (owner, registry, accept);

        /// <summary>Validates and adds a definition during mod initialization.</summary>
        /// <param name="definition">The definition to register. Its ID must belong to this registrar's mod.</param>
        /// <returns>The stored definition, with collections normalized where applicable.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException">The ID belongs to a different namespace.</exception>
        /// <exception cref="InvalidDataException">The definition is invalid or belongs to a different item registrar.</exception>
        /// <exception cref="InvalidOperationException">Registration is closed, the ID is already in use, or the call is on a different thread.</exception>
        public T Register(T definition)
        {
            if (definition == null)
            {
                throw new ArgumentNullException(nameof(definition));
            }
            if (definition.Id.Owner != _owner)
            {
                throw new ArgumentException($"Definition '{definition.Id}' must belong to mod '{_owner}'.", nameof(definition));
            }
            if (_accept?.Invoke(definition) == false)
            {
                throw new InvalidDataException($"Definition '{definition.Id}' belongs to the other item registrar. Fluids require a phase.");
            }
            return _registry.Add(definition);
        }
    }

    internal sealed class DefinitionRegistry<T> where T : class, IContentDefinition
    {
        private readonly SortedDictionary<ContentId, T> _definitions = new();
        private readonly ContentRegistry _owner;
        private readonly Func<T, T> _validate;

        internal DefinitionRegistry(ContentRegistry owner, Func<T, T> validate)
        {
            (_owner, _validate) = (owner, validate);
            View = new ReadOnlyDictionary<ContentId, T>(_definitions);
        }

        internal IReadOnlyDictionary<ContentId, T> View { get; }

        internal T Add(T definition)
        {
            _owner.CheckOpen();
            if (!definition.Id.IsValid || definition.Id.Owner == "native")
            {
                throw new InvalidDataException($"Invalid or reserved content ID '{definition.Id}'.");
            }
            var immutable = _validate(definition);
            if (!_definitions.TryAdd(immutable.Id, immutable))
            {
                throw new InvalidOperationException($"Duplicate {typeof(T).Name} '{immutable.Id}'.");
            }
            return immutable;
        }
    }

    internal sealed class ContentRegistry
    {
        private readonly Action _checkThread;
        private bool _frozen;
        internal AssetPaths Paths { get; }
        internal DefinitionRegistry<ItemDefinition> Items { get; }
        internal DefinitionRegistry<RecipeDefinition> Recipes { get; }
        internal DefinitionRegistry<ResearchDefinition> Research { get; }
        internal DefinitionRegistry<CategoryDefinition> BuildCategories { get; }
        internal DefinitionRegistry<CategoryDefinition> ResearchCategories { get; }

        internal ContentRegistry(AssetPaths paths, Action checkThread)
        {
            (Paths, _checkThread) = (paths, checkThread);
            Items = new(this, ValidateItem);
            Recipes = new(this, ValidateRecipe);
            Research = new(this, ValidateResearch);
            BuildCategories = new(this, ValidateCategory);
            ResearchCategories = new(this, ValidateCategory);
            BuildCategories.Add(new CategoryDefinition(PartRegistry.StructureCategory, "StellarWorks"));
        }

        internal void CheckOpen()
        {
            _checkThread();
            if (_frozen)
            {
                throw new InvalidOperationException("Content registration has closed.");
            }
        }

        internal void Freeze(PartRegistry parts)
        {
            ValidateReferences(parts, null, null, null);
            _frozen = true;
        }

        internal object Describe(Func<AssetReference?, string?> iconDigest) => new
        {
            Items = Items.View.Values.Select(item =>
            {
                var entry = new
                {
                    item.Id, item.Name, item.Description, item.NameKey, item.DescriptionKey, Icon = iconDigest(item.Icon),
                    item.StackSize, item.Mass, item.Phase, item.FluidColorRgb, Metadata = JsonData.Canonical(item.Metadata.ToJson())
                };
                if (item.Tags.Count == 0)
                {
                    return (object)entry;
                }

                var taggedEntry = JObject.FromObject(entry, JsonData.Serializer());
                taggedEntry.Add(nameof(ItemDefinition.Tags), new JArray(item.Tags));
                return taggedEntry;
            }),
            CraftingRulesVersion = 3,
            Recipes = Recipes.View.Values,
            Research = Research.View.Values.Select(tech => DescribeResearch(tech, iconDigest)),
            BuildCategories = DescribeCategories(BuildCategories.View.Values, iconDigest),
            ResearchCategories = DescribeCategories(ResearchCategories.View.Values, iconDigest)
        };

        private static IEnumerable<object> DescribeCategories(IEnumerable<CategoryDefinition> categories,
            Func<AssetReference?, string?> iconDigest) => categories.Select(category =>
            new { category.Id, category.Name, category.NameKey, category.Order, Icon = iconDigest(category.Icon) });

        private static object DescribeResearch(ResearchDefinition tech, Func<AssetReference?, string?> iconDigest)
        {
            var entry = new
            {
                tech.Id, tech.Name, tech.Description, tech.NameKey, tech.DescriptionKey, Icon = iconDigest(tech.Icon),
                tech.Category, tech.Prerequisites, tech.Costs, tech.UnlocksParts, tech.UnlocksRecipes
            };
            if (tech.NodeStyle is not { } style)
            {
                return entry;
            }

            var serializer = JsonData.Serializer();
            var styledEntry = JObject.FromObject(entry, serializer);
            var nodeStyle = JObject.FromObject(new
            {
                style.BackgroundColorRgb, style.BorderColorRgb, style.BorderWidth, Icon = iconDigest(style.Icon)
            }, serializer);
            if (style.IconPart is { } part)
            {
                nodeStyle.Add(nameof(ResearchNodeStyle.IconPart), JObject.FromObject(part, serializer));
            }
            styledEntry.Add(nameof(ResearchDefinition.NodeStyle), nodeStyle);
            return styledEntry;
        }

        internal void ValidateReferences(PartRegistry parts, Func<uint, bool>? solid, Func<uint, bool>? fluid, Func<ushort, bool>? research)
        {
            ValidatePartReferences(parts, solid, fluid, research);
            ValidateResearchReferences(parts, solid, research);
            foreach (var recipe in Recipes.View.Values)
            {
                RequireItemReference(recipe.Id, recipe.OutputItem, solid, isFluid: false);
                foreach (var ingredient in recipe.Ingredients)
                {
                    RequireItemReference(recipe.Id, ingredient.Item, solid, isFluid: false);
                }
            }
            if (research == null)
            {
                CheckResearchCycles();
            }
        }

        private void ValidatePartReferences(PartRegistry parts, Func<uint, bool>? solid, Func<uint, bool>? fluid,
            Func<ushort, bool>? research)
        {
            foreach (var part in parts.Definitions.Values)
            {
                Require(BuildCategories.View.ContainsKey(part.Category) || TryStockTab(part.Category, out _),
                    part.Id, $"unknown build category '{part.Category}'");

                foreach (var cost in part.Costs)
                {
                    RequireItemReference(part.Id, cost.Item, solid, isFluid: false);
                }
                foreach (var technology in part.Research)
                {
                    RequireResearchReference(part.Id, technology, research);
                }
                foreach (var spec in part.Components)
                {
                    if (spec.Type == ResourceComponentIds.FluidProducer || spec.Type == ResourceComponentIds.FluidConsumer)
                    {
                        var fluidId = NativeFluidIds.FromConfiguration(spec.Configuration);
                        RequireItemReference(part.Id, fluidId, fluid, isFluid: true);
                    }
                }
            }
        }

        private void ValidateResearchReferences(PartRegistry parts, Func<uint, bool>? solid, Func<ushort, bool>? research)
        {
            foreach (var technology in Research.View.Values)
            {
                if (technology.Category is { } category)
                {
                    Require(ResearchCategories.View.ContainsKey(category), technology.Id, $"unknown research category '{category}'");
                }
                foreach (var prerequisite in technology.Prerequisites)
                {
                    RequireResearchReference(technology.Id, prerequisite, research);
                }
                foreach (var cost in technology.Costs)
                {
                    RequireItemReference(technology.Id, cost.Item, solid, isFluid: false);
                }
                foreach (var part in technology.UnlocksParts)
                {
                    Require(parts.Definitions.ContainsKey(part), technology.Id, $"unknown or unsupported part unlock '{part}'");
                }
                foreach (var recipe in technology.UnlocksRecipes)
                {
                    Require(Recipes.View.ContainsKey(recipe), technology.Id, $"unknown recipe unlock '{recipe}'");
                }
            }
        }

        private void RequireItemReference(ContentId owner, ContentId item, Func<uint, bool>? nativeCheck, bool isFluid)
        {
            var native = isFluid ? TryNative(item, uint.MaxValue, out var number) : TryNativeItem(item, out number);
            var found = (Items.View.TryGetValue(item, out var definition) && definition.Phase.HasValue == isFluid) ||
                (native && (nativeCheck?.Invoke(number) ?? true));
            Require(found, owner, $"unknown {(isFluid ? "fluid" : "solid item")} '{item}'");
        }

        private void RequireResearchReference(ContentId owner, ContentId technology, Func<ushort, bool>? nativeCheck) =>
            Require(Research.View.ContainsKey(technology) ||
                (TryNative(technology, ushort.MaxValue, out var number) && (nativeCheck?.Invoke((ushort)number) ?? true)),
                owner, $"unknown research '{technology}'");

        internal static bool ValidReference(ContentId id, uint maximum = uint.MaxValue) =>
            id.IsValid && (id.Owner != "native" || TryNative(id, maximum, out _));

        private static bool ValidItemReference(ContentId id) => id.IsValid && (id.Owner != "native" || TryNativeItem(id, out _));

        internal static bool TryNativeItem(ContentId id, out uint number)
        {
            if (id == Item.Native.BuildTool)
            {
                number = 0;
                return true;
            }
            return TryNative(id, uint.MaxValue, out number);
        }

        internal static bool TryNative(ContentId id, uint maximum, out uint number)
        {
            number = 0;
            return id.Owner == "native" && uint.TryParse(id.Name, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number > 0 && number <= maximum && number.ToString(CultureInfo.InvariantCulture) == id.Name;
        }

        internal static bool TryStockTab(ContentId id, out int index)
        {
            index = 0;
            return id.Owner == "native" && int.TryParse(id.Name, NumberStyles.None, CultureInfo.InvariantCulture, out index) &&
                index is >= 0 and <= 255 && index.ToString(CultureInfo.InvariantCulture) == id.Name;
        }

        private void CheckResearchCycles()
        {
            var remaining = Research.View.Values.ToDictionary(tech => tech.Id,
                tech => tech.Prerequisites.Count(id => id.Owner != "native"));
            var dependents = Research.View.Values
                .SelectMany(tech => tech.Prerequisites.Where(id => id.Owner != "native").Select(id => (id, tech.Id)))
                .ToLookup(pair => pair.id, pair => pair.Id);
            var ready = new Queue<ContentId>(remaining.Where(pair => pair.Value == 0).Select(pair => pair.Key));
            var visited = 0;
            while (ready.Count != 0)
            {
                var id = ready.Dequeue();
                visited++;
                foreach (var dependent in dependents[id])
                {
                    if (--remaining[dependent] == 0)
                    {
                        ready.Enqueue(dependent);
                    }
                }
            }
            if (visited != remaining.Count)
            {
                throw new InvalidDataException($"Research dependency cycle prevents '{remaining.First(pair => pair.Value > 0).Key}' from unlocking.");
            }
        }

        private ItemDefinition ValidateItem(ItemDefinition definition)
        {
            ValidatePresentation(definition.Id, definition.Name, definition.Description, definition.NameKey, definition.DescriptionKey, definition.Icon);
            Require(definition.StackSize > 0 && float.IsFinite(definition.Mass) && definition.Mass is >= 0 and <= 1_000_000 &&
                (!definition.Phase.HasValue || Enum.IsDefined(typeof(FluidPhase), definition.Phase.Value)) &&
                definition.FluidColorRgb <= 0xFFFFFF && definition.Metadata != null, definition.Id, "invalid item settings");
            if (ReferenceEquals(definition.Tags, Array.Empty<string>()))
            {
                return definition;
            }

            var tags = definition.Tags?.Distinct(StringComparer.Ordinal).OrderBy(tag => tag, StringComparer.Ordinal).ToArray();
            if (tags == null || tags.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidDataException($"Content '{definition.Id}': item tags must be a list of non-blank strings.");
            }
            return definition with { Tags = Array.AsReadOnly(tags) };
        }

        private RecipeDefinition ValidateRecipe(RecipeDefinition definition)
        {
            ValidatePresentation(definition.Id, definition.Name, "", definition.NameKey, null, null);
            Require(ValidItemReference(definition.OutputItem) && definition.OutputQuantity is > 0 and <= byte.MaxValue,
                definition.Id, "invalid recipe output (1–255 items)");
            Require(ValidCosts(definition.Ingredients) && definition.Ingredients.Count > 0,
                definition.Id, "recipes require distinct ingredients (1–255 items each)");
            return definition with { Ingredients = Array.AsReadOnly(definition.Ingredients.OrderBy(ingredient => ingredient.Item).ToArray()) };
        }

        private ResearchDefinition ValidateResearch(ResearchDefinition definition)
        {
            ValidatePresentation(definition.Id, definition.Name, definition.Description, definition.NameKey, definition.DescriptionKey, definition.Icon);
            var style = definition.NodeStyle;
            if (style != null)
            {
                Require((style.BackgroundColorRgb ?? 0) <= 0xFFFFFF && (style.BorderColorRgb ?? 0) <= 0xFFFFFF,
                    definition.Id, "research node colors must be 24-bit RGB values");
                Require(style.BorderWidth is null or >= 0 and <= ResearchNodeStyle.MaximumBorderWidth,
                    definition.Id, "research node border width must be between 0 and 8");
                if (style.Icon is { } icon)
                {
                    Paths.Validate(icon);
                }
                Require(style.IconPart is not { } part || ValidReference(part, ushort.MaxValue), definition.Id, "invalid research node icon part");
                if (style == new ResearchNodeStyle())
                {
                    style = null;
                }
            }
            ValidateReferences(definition.Id, definition.Prerequisites, ushort.MaxValue);
            ValidateReferences(definition.Id, definition.UnlocksParts, ushort.MaxValue);
            ValidateReferences(definition.Id, definition.UnlocksRecipes, uint.MaxValue);
            Require(!definition.Prerequisites.Contains(definition.Id), definition.Id, "self-referencing prerequisite");
            Require(!definition.Category.HasValue || definition.Category.Value.IsValid, definition.Id, "invalid research category");
            Require(ValidCosts(definition.Costs), definition.Id, "invalid or duplicate research costs (1–255 each)");
            return definition with
            {
                NodeStyle = style,
                Prerequisites = Array.AsReadOnly(definition.Prerequisites.OrderBy(id => id).ToArray()),
                UnlocksParts = Array.AsReadOnly(definition.UnlocksParts.OrderBy(id => id).ToArray()),
                UnlocksRecipes = Array.AsReadOnly(definition.UnlocksRecipes.OrderBy(id => id).ToArray()),
                Costs = Array.AsReadOnly(definition.Costs.OrderBy(cost => cost.Item).ToArray())
            };
        }

        private CategoryDefinition ValidateCategory(CategoryDefinition definition)
        {
            ValidatePresentation(definition.Id, definition.Name, "", definition.NameKey, null, definition.Icon);
            Require(definition.Order is >= -10000 and <= 10000, definition.Id, "invalid category order");
            return definition;
        }

        private void ValidatePresentation(ContentId id, string name, string description, string? nameKey, string? descriptionKey, AssetReference? icon)
        {
            Require(!string.IsNullOrWhiteSpace(name) && name.Length <= 120 && description != null && description.Length <= 2048,
                id, "invalid name or description");
            Require(Localization.LocalizationService.IsContentKey(nameKey) && Localization.LocalizationService.IsContentKey(descriptionKey),
                id, "localization needs a mod-local key or a native Table/Entry reference");
            if (icon != null)
            {
                Paths.Validate(icon);
            }
        }

        private static void ValidateReferences(ContentId owner, IReadOnlyList<ContentId> references, uint maximum) =>
            Require(references != null && references.Count <= 256 && references.All(id => ValidReference(id, maximum)) &&
                references.Distinct().Count() == references.Count, owner, "invalid or duplicate content references");

        internal static bool ValidCosts(IReadOnlyList<ItemCost> costs) =>
            costs != null && costs.Count <= 64 && costs.All(cost => cost != null && ValidItemReference(cost.Item) && cost.Quantity is > 0 and <= 255) &&
            costs.Select(cost => cost.Item).Distinct().Count() == costs.Count;

        private static void Require(bool condition, ContentId owner, string detail)
        {
            if (!condition)
            {
                throw new InvalidDataException($"Content '{owner}': {detail}.");
            }
        }
    }
}
