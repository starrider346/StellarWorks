using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Parts;

namespace StellarWorks.Content
{
    public enum FluidPhase { Liquid, Gas }

    public interface IContentDefinition
    {
        ContentId Id { get; }
    }

    public sealed record ItemDefinition(ContentId Id, string Name) : IContentDefinition
    {
        public string Description { get; init; } = "";
        public string? NameKey { get; init; }
        public string? DescriptionKey { get; init; }
        public AssetReference? Icon { get; init; }
        public byte StackSize { get; init; } = 50;
        public float Mass { get; init; }
        public FluidPhase? Phase { get; init; }
        public uint FluidColorRgb { get; init; } = 0x68B1D6;
        public ComponentConfiguration Metadata { get; init; } = ComponentConfiguration.Empty;
    }

    public sealed record RecipeDefinition(ContentId Id, string Name, ContentId OutputItem, int OutputQuantity = 1) : IContentDefinition
    {
        public string? NameKey { get; init; }
        public IReadOnlyList<ItemCost> Ingredients { get; init; } = Array.Empty<ItemCost>();
    }

    public sealed record CategoryDefinition(ContentId Id, string Name) : IContentDefinition
    {
        public int Order { get; init; }
        public string? NameKey { get; init; }
        public AssetReference? Icon { get; init; }
    }

    public sealed record ResearchNodeStyle
    {
        internal const float MaximumBorderWidth = 8;

        public uint? BackgroundColorRgb { get; init; }

        public uint? BorderColorRgb { get; init; }

        public float? BorderWidth { get; init; }

        public AssetReference? Icon { get; init; }

        public ContentId? IconPart { get; init; }
    }

    public sealed record ResearchDefinition(ContentId Id, string Name) : IContentDefinition
    {
        public string Description { get; init; } = "";
        public string? NameKey { get; init; }
        public string? DescriptionKey { get; init; }
        public AssetReference? Icon { get; init; }
        public ResearchNodeStyle? NodeStyle { get; init; }
        public ContentId? Category { get; init; }
        public IReadOnlyList<ContentId> Prerequisites { get; init; } = Array.Empty<ContentId>();
        public IReadOnlyList<ItemCost> Costs { get; init; } = Array.Empty<ItemCost>();
        public IReadOnlyList<ContentId> UnlocksParts { get; init; } = Array.Empty<ContentId>();

        /// <summary>Recipes that require this technology. A recipe listed by several technologies requires all of them.</summary>
        public IReadOnlyList<ContentId> UnlocksRecipes { get; init; } = Array.Empty<ContentId>();
    }


}
