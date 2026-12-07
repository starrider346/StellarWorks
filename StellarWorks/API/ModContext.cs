using StellarWorks.Assets;
using StellarWorks.Configuration;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Gameplay;
using StellarWorks.Input;
using StellarWorks.Localization;
using StellarWorks.Parts;
using StellarWorks.Persistence;

namespace StellarWorks.API
{
    /// <summary>Provides registration and runtime services for a mod namespace.</summary>
    /// <remarks>Obtain the context from <see cref="StellarWorksApi.RegisterMod(string)"/> during mod initialization and reuse it across the mod.</remarks>
    public sealed class ModContext
    {
        private readonly Framework _framework;

        internal ModContext(Framework framework, string id)
        {
            _framework = framework;
            Id = id;
            Assets = new ModAssets(framework.Models, id);
            Parts = new PartRegistration(framework.Parts, id);
            Components = new ComponentRegistration(framework.Components, id);
            var registry = framework.Content;
            Content = new ContentRegistryView(registry, framework.Parts);
            Items = new(id, registry.Items, item => !item.Phase.HasValue);
            Fluids = new(id, registry.Items, item => item.Phase.HasValue);
            Recipes = new(id, registry.Recipes);
            Research = new(id, registry.Research);
            BuildCategories = new(id, registry.BuildCategories);
            ResearchCategories = new(id, registry.ResearchCategories);
            Persistence = new ModPersistence(framework, id);
            Events = new ModEvents(framework.Gameplay, id);
            Configuration = new ModConfiguration(framework, id);
            Input = new ModInput(framework.Input, id);
            Console = new ModConsole(framework.Console, id);
            Localization = new ModLocalization(framework.Localization, id);
            World = new ModWorld(framework);
            Logger = new ModLogger(id, framework.Log);
        }

        /// <summary>Gets the namespace registered for this mod.</summary>
        public string Id { get; }
        internal string? DisplayName { get; set; }
        /// <summary>Gets the service for loading and instantiating mod assets.</summary>
        public ModAssets Assets { get; }
        /// <summary>Gets the registrar for buildable parts owned by this mod.</summary>
        public PartRegistration Parts { get; }
        /// <summary>Gets the registrar for custom part component types.</summary>
        public ComponentRegistration Components { get; }
        /// <summary>Gets read-only views of shared content definitions.</summary>
        public ContentRegistryView Content { get; }
        /// <summary>Gets the registrar for solid items. Register definitions with a fluid phase through <see cref="Fluids"/>.</summary>
        public ContentRegistration<ItemDefinition> Items { get; }
        /// <summary>Gets the registrar for fluid items, which require a <see cref="ItemDefinition.Phase"/>.</summary>
        public ContentRegistration<ItemDefinition> Fluids { get; }
        /// <summary>Registers recipes for every crafting bench during mod initialization.</summary>
        /// <remarks>
        /// Use native or registered solid items and quantities from 1 to 255.
        /// List a recipe ID in <see cref="ResearchDefinition.UnlocksRecipes"/> to make it require that technology.
        /// </remarks>
        /// <example>
        /// <code>
        /// var plate = new ContentId(mod.Id, "copper_plate");
        /// mod.Items.Register(new ItemDefinition(plate, "Copper Plate"));
        /// mod.Recipes.Register(new RecipeDefinition(plate, "Copper Plate", plate, 2)
        /// {
        ///     Ingredients = new[] { new ItemCost(Item.Native.Copper, 1) }
        /// });
        /// </code>
        /// </example>
        public ContentRegistration<RecipeDefinition> Recipes { get; }
        /// <summary>Gets the registrar for research technologies.</summary>
        public ContentRegistration<ResearchDefinition> Research { get; }
        /// <summary>Gets the registrar for categories shown in the build menu.</summary>
        public ContentRegistration<CategoryDefinition> BuildCategories { get; }
        /// <summary>Gets the registrar for categories shown in the research tree.</summary>
        public ContentRegistration<CategoryDefinition> ResearchCategories { get; }
        /// <summary>Gets the mod's access to storage and persistent entity IDs.</summary>
        public ModPersistence Persistence { get; }
        /// <summary>Gets the gameplay and resource events available to the mod.</summary>
        public ModEvents Events { get; }
        /// <summary>Gets the mod's settings and configuration migration service.</summary>
        public ModConfiguration Configuration { get; }
        /// <summary>Gets the mod's keybinding and input action service.</summary>
        public ModInput Input { get; }
        /// <summary>Gets the service for local console commands and output.</summary>
        public ModConsole Console { get; }
        /// <summary>Gets the mod's translation lookup and locale settings.</summary>
        public ModLocalization Localization { get; }
        /// <summary>Gets access to the current world and its gameplay operations.</summary>
        public ModWorld World { get; }
        /// <summary>Gets the logger that prefixes entries with the mod namespace.</summary>
        public ModLogger Logger { get; }

        /// <summary>Registers a client-local PNG or JPEG for the world loading screen during mod initialization.</summary>
        /// <param name="id">A unique wallpaper ID within this mod.</param>
        /// <param name="path">The image path relative to this mod's asset root.</param>
        /// <remarks>
        /// Place loose assets under <c>Mods/StellarWorks/&lt;mod-id&gt;/</c> or use the embedded
        /// resource name <c>StellarWorks.Assets/&lt;path&gt;</c> with an asset assembly.
        /// At load time StellarWorks picks a usable mod wallpaper first, then falls back to the bundled StellarDrive screenshot.
        /// When multiple wallpapers are usable, it cycles through them every five seconds with a half-second fade.
        /// </remarks>
        /// <example><code>mod.RegisterLoadingWallpaper("nebula", "wallpapers/nebula.jpg");</code></example>
        public void RegisterLoadingWallpaper(string id, string path) => _framework.RegisterLoadingWallpaper(Id, id, path);
    }
}
