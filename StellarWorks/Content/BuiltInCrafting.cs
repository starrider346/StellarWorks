using System.Numerics;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Parts;

namespace StellarWorks.Content
{
    internal static class BuiltInCrafting
    {
        private const string PartsBuildCategory = "native:3";
        private const ushort ResearchTablePartId = 22;
        internal static readonly ContentId Bench = new("stellarworks", "crafting_bench");

        internal static void Register(Framework framework)
        {
            new PartBuilder(framework.Parts, Bench)
                .WithName("Crafting Bench")
                .WithDescription("Turn materials from your inventory into tools and other items.")
                .WithNativeModel(ResearchTablePartId)
                .WithCategory(PartsBuildCategory)
                .WithMass(48)
                .WithPlacement(PlacementSurface.Floor, "bottom")
                .WithSocket(new SocketDefinition("bottom", SocketKind.Structural, Vector3.Zero))
                .WithCost(Item.Native.Iron, 5)
                .WithCost(Item.Native.Copper, 3)
                .Register();

            var recipes = new ContentRegistration<RecipeDefinition>(Bench.Owner, framework.Content.Recipes);
            recipes.Register(Tool("build_tool", "Build Tool", Item.Native.BuildTool, 2, 1));
            recipes.Register(Tool("recycler", "Recycler", Item.Native.RecyclerTool, 1, 2));
            recipes.Register(Tool("mining_laser", "Mining Laser", Item.Native.MiningLaser, 2, 1));
        }

        private static RecipeDefinition Tool(string id, string name, ContentId item, int iron, int copper) =>
            new(new ContentId(Bench.Owner, id), name, item)
            {
                Ingredients = new[] { new ItemCost(Item.Native.Iron, iron), new ItemCost(Item.Native.Copper, copper) }
            };
    }
}
