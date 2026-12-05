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
    public sealed class ModContext
    {
        internal ModContext(Framework framework, string id)
        {
            Id = id;
            Assets = new ModAssets(framework.Models, id);
            Parts = new PartRegistration(framework.Parts, id);
            Components = new ComponentRegistration(framework.Components, id);
            var registry = framework.Content;
            Content = new ContentRegistryView(registry, framework.Parts);
            Items = new(id, registry.Items, item => !item.Phase.HasValue);
            Fluids = new(id, registry.Items, item => item.Phase.HasValue);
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

        public string Id { get; }
        internal string? DisplayName { get; set; }
        public ModAssets Assets { get; }
        public PartRegistration Parts { get; }
        public ComponentRegistration Components { get; }
        public ContentRegistryView Content { get; }
        public ContentRegistration<ItemDefinition> Items { get; }
        public ContentRegistration<ItemDefinition> Fluids { get; }
        public ContentRegistration<ResearchDefinition> Research { get; }
        public ContentRegistration<CategoryDefinition> BuildCategories { get; }
        public ContentRegistration<CategoryDefinition> ResearchCategories { get; }
        public ModPersistence Persistence { get; }
        public ModEvents Events { get; }
        public ModConfiguration Configuration { get; }
        public ModInput Input { get; }
        public ModConsole Console { get; }
        public ModLocalization Localization { get; }
        public ModWorld World { get; }
        public ModLogger Logger { get; }
    }
}
