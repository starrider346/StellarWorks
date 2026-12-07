using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Parts;

namespace StellarWorks.Content
{
    /// <summary>Specifies how a fluid item is represented by the game.</summary>
    public enum FluidPhase
    {
        /// <summary>A fluid in the liquid phase.</summary>
        Liquid,

        /// <summary>A fluid in the gas phase.</summary>
        Gas
    }

    /// <summary>Identifies a definition that can be registered as content.</summary>
    public interface IContentDefinition
    {
        /// <summary>Gets the namespaced ID of the definition.</summary>
        ContentId Id { get; }
    }

    /// <summary>Describes a registered solid item or fluid.</summary>
    /// <param name="Id">The namespaced ID of the item.</param>
    /// <param name="Name">The fallback display name.</param>
    public sealed record ItemDefinition(ContentId Id, string Name) : IContentDefinition
    {
        /// <summary>Gets or sets the fallback item description.</summary>
        public string Description { get; init; } = "";
        /// <summary>Gets or sets the localization key for the item name.</summary>
        public string? NameKey { get; init; }
        /// <summary>Gets or sets the localization key for the item description.</summary>
        public string? DescriptionKey { get; init; }
        /// <summary>Gets or sets the optional image used as the item icon.</summary>
        public AssetReference? Icon { get; init; }
        /// <summary>Gets or sets the maximum items per stack, from 1 to 255.</summary>
        public byte StackSize { get; init; } = 50;
        /// <summary>Gets or sets the mass per item in game units, from 0 to 1,000,000.</summary>
        public float Mass { get; init; }
        /// <summary>Gets or sets the fluid phase. A <see langword="null"/> phase identifies a solid item.</summary>
        public FluidPhase? Phase { get; init; }
        /// <summary>Gets or sets the fluid display color as a 24-bit <c>0xRRGGBB</c> value.</summary>
        public uint FluidColorRgb { get; init; } = 0x68B1D6;
        /// <summary>Gets or sets the item's case-sensitive tags. Each tag must contain a non-whitespace character.</summary>
        /// <remarks>Registration stores a read-only list of unique tags in ordinal order.</remarks>
        public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
        /// <summary>Gets or sets custom metadata attached to the definition.</summary>
        public ComponentConfiguration Metadata { get; init; } = ComponentConfiguration.Empty;
    }

    /// <summary>Defines a crafting bench recipe for solid items.</summary>
    /// <param name="Id">The namespaced ID of the recipe.</param>
    /// <param name="Name">The fallback recipe name.</param>
    /// <param name="OutputItem">The native or registered solid item produced.</param>
    /// <param name="OutputQuantity">The count produced per craft, from 1 to 255.</param>
    public sealed record RecipeDefinition(ContentId Id, string Name, ContentId OutputItem, int OutputQuantity = 1) : IContentDefinition
    {
        /// <summary>Gets or sets the localization key for the recipe name.</summary>
        public string? NameKey { get; init; }
        /// <summary>Gets or sets the required ingredients. Supply distinct solid items with quantities from 1 to 255.</summary>
        public IReadOnlyList<ItemCost> Ingredients { get; init; } = Array.Empty<ItemCost>();
    }

    /// <summary>Defines a category for the build menu or research tree.</summary>
    /// <param name="Id">The namespaced ID of the category.</param>
    /// <param name="Name">The fallback category name.</param>
    public sealed record CategoryDefinition(ContentId Id, string Name) : IContentDefinition
    {
        /// <summary>Gets or sets the category's sort order, from -10,000 to 10,000.</summary>
        public int Order { get; init; }
        /// <summary>Gets or sets the localization key for the category name.</summary>
        public string? NameKey { get; init; }
        /// <summary>Gets or sets the optional category icon.</summary>
        public AssetReference? Icon { get; init; }
    }

    /// <summary>Provides optional visual overrides for a research tree node.</summary>
    public sealed record ResearchNodeStyle
    {
        internal const float MaximumBorderWidth = 8;

        /// <summary>Gets or sets the node fill color as a 24-bit RGB value.</summary>
        public uint? BackgroundColorRgb { get; init; }

        /// <summary>Gets or sets the node border color as a 24-bit RGB value.</summary>
        public uint? BorderColorRgb { get; init; }

        /// <summary>Gets or sets the node border width, from 0 to 8.</summary>
        public float? BorderWidth { get; init; }

        /// <summary>Gets or sets an optional icon asset for the node.</summary>
        public AssetReference? Icon { get; init; }

        /// <summary>Gets or sets the ID of a part whose thumbnail can be used for the node.</summary>
        public ContentId? IconPart { get; init; }
    }

    /// <summary>Defines a research technology, including its costs, prerequisites and unlocks.</summary>
    /// <param name="Id">The namespaced ID of the technology.</param>
    /// <param name="Name">The fallback technology name.</param>
    public sealed record ResearchDefinition(ContentId Id, string Name) : IContentDefinition
    {
        /// <summary>Gets or sets the fallback description shown for this technology.</summary>
        public string Description { get; init; } = "";
        /// <summary>Gets or sets the localization key for the technology name.</summary>
        public string? NameKey { get; init; }
        /// <summary>Gets or sets the localization key for the technology description.</summary>
        public string? DescriptionKey { get; init; }
        /// <summary>Gets or sets the optional icon for this technology.</summary>
        public AssetReference? Icon { get; init; }
        /// <summary>Gets or sets the optional visual overrides for its research tree node.</summary>
        public ResearchNodeStyle? NodeStyle { get; init; }
        /// <summary>Gets or sets the ID of the optional research category.</summary>
        public ContentId? Category { get; init; }
        /// <summary>Gets or sets the technology IDs that must be unlocked first.</summary>
        public IReadOnlyList<ContentId> Prerequisites { get; init; } = Array.Empty<ContentId>();
        /// <summary>Gets or sets the distinct solid item costs, with quantities from 1 to 255.</summary>
        public IReadOnlyList<ItemCost> Costs { get; init; } = Array.Empty<ItemCost>();
        /// <summary>Gets or sets the part IDs unlocked by this technology.</summary>
        public IReadOnlyList<ContentId> UnlocksParts { get; init; } = Array.Empty<ContentId>();

        /// <summary>Recipes that require this technology. A recipe listed by several technologies requires all of them.</summary>
        public IReadOnlyList<ContentId> UnlocksRecipes { get; init; } = Array.Empty<ContentId>();
    }


}
