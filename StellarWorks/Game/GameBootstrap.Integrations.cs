using Managers.Common;
using Players;
using Players.Services;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Game.Internal;
using StellarWorks.Game.Internal.Resources;
using StellarWorks.Game.Internal.UI;
using StellarWorks.Resources;
using UnityEngine;
using UnityEngine.Rendering;

namespace StellarWorks.Game
{
    internal sealed partial class GameBootstrap
    {
        private const string NativeCoreReady = "native-core-ready";

        private void InstallIntegrations()
        {
            var modules = _framework.Modules;
            var integrations = new NativeIntegrations(_framework);
            InstallCoreIntegrations(modules, integrations);
            modules.Start(NativeCoreReady, () => null, integrations.RequiredModules);
            InstallGameplayIntegrations(modules, integrations);
            modules.Start("native-ready", () => null,
                integrations.RequiredModules.Concat(new[] { "built-in-fluids", "built-in-crafting" }).ToArray());
            InstallOptionalIntegrations(modules, integrations);
            integrations.Report();
        }

        private void InstallCoreIntegrations(Modules modules, NativeIntegrations integrations)
        {
            modules.Start("unity-content", () => Factory = new NativePartFactory(_framework), "parts");
            modules.Start("fishnet", () => Network = new NetworkBridge(this), "core");
            integrations.Start("native-scene", true, plan =>
                plan.Add(PatchTargets.Method(typeof(MainGameSceneInitializer), "Start", typeof(void)),
                    typeof(GameBootstrap), prefix: nameof(GuardMainGame), finalizer: nameof(MainGameStartFailed)));
            integrations.Start("native-world", true, plan =>
            {
                PatchTargets.Getter(typeof(PlayersClientTracker), nameof(PlayersClientTracker.LocalPlayer), typeof(TrackedPlayerLocalClient));
                SavePatches.DescribeWorld(plan);
            }, "gameplay");
            integrations.Start("native-content", true, plan =>
            {
                var content = new ContentPatches(Factory);
                content.Describe(plan);
                Content = content;
            }, "unity-content");
            integrations.Start("native-parts", true, PartPatches.Describe, "native-world", "native-content");
            integrations.Start("native-construction", true, ConstructionPatches.Describe, "native-parts");
            integrations.Start("native-save", true, SavePatches.Describe, "native-world", "native-parts", "persistence");
            integrations.Start("native-network", true, plan => Network!.Describe(plan), "fishnet", "native-world", "native-parts");
        }

        private void InstallGameplayIntegrations(Modules modules, NativeIntegrations integrations)
        {
            integrations.Start("native-observation", true, GameplayPatches.DescribeClientObservation, NativeCoreReady);
            integrations.Start("native-jigsaw-placement", true, JigsawPlacementPatches.Describe, NativeCoreReady);
            integrations.Start("native-players", true, GameplayPatches.DescribePlayers, NativeCoreReady);
            integrations.Start("native-network-interest", true, NetworkBridge.DescribeInterest, NativeCoreReady);
            integrations.Start("native-research", true, GameplayPatches.DescribeResearch, NativeCoreReady);
            integrations.Start("native-part-resistance", true, ImpactPatches.DescribeResistance, NativeCoreReady);
            integrations.Start("native-part-destruction", true, ImpactPatches.DescribeDestruction, NativeCoreReady);

            integrations.Start("native-power", true, ResourcePatches.DescribePower, NativeCoreReady, "resources");
            integrations.Start("native-fluids", true, FluidPatches.Describe, NativeCoreReady, "resources");
            integrations.Start("native-signals", true, SignalPatches.Describe, NativeCoreReady, "resources");
            integrations.Start("native-thrust", true, ResourcePatches.DescribeThrust, "native-power", "native-fluids");
            integrations.Start("native-part-storage", true, NativePartStorage.Describe, NativeCoreReady);

            integrations.Start("native-items", true, ItemAndResearchPatches.DescribeItems, NativeCoreReady);
            modules.Start("built-in-fluids", () =>
            {
                BuiltInFluidIds.Register(_framework.Content);
                return null;
            }, "native-items", "native-fluids");
            integrations.Start("native-inventories", true, NativeInventory.Describe, "native-players");
            integrations.Start("native-research-settings", true, ItemAndResearchPatches.DescribeResearch, NativeCoreReady);
            integrations.Start("native-part-interactions", true, PartInteraction.Describe, "native-observation");
            integrations.Start("native-crafting", true, NativeWorld.DescribeCrafting, "native-inventories", "native-part-interactions");
            modules.Start("built-in-crafting", () =>
            {
                BuiltInCrafting.Register(_framework);
                return null;
            }, "native-crafting", "native-items");
        }

        private void InstallOptionalIntegrations(Modules modules, NativeIntegrations integrations)
        {
            integrations.Start("native-part-outlines", false, PartPatches.DescribeOutlines, "native-parts");
            integrations.Start("native-socket-labels", false, NativeSocketLabel.Describe, "native-parts");
            integrations.Start("native-fluid-cable-labels", false, FluidCableLabelPatches.Describe, "native-items");
            integrations.Start("native-research-ui", false, ItemAndResearchPatches.DescribeResearchUi, "native-research-settings");
            integrations.Start("native-build-menu-layout", false, BuildMenuPatches.Describe, "native-ready");
            if (!Application.isBatchMode && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                integrations.Start("native-loading-screen", false, NativeLoadingScreen.Describe, "native-ready");
                modules.Start("unity-loading-screen", () => LoadingScreen = new NativeLoadingScreen(this, _framework),
                    "native-loading-screen");
            }

            modules.Start("unity-locale", () => new NativeLocale(_framework), "localization");
            modules.Start("unity-keyboard", () => _keyboard = new NativeKeyboard(_framework), "input");
            integrations.Start("native-menu-input", false, MenuInputCapture.Describe, "input");
            if (!Application.isBatchMode && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                modules.Start("unity-crafting", () => Crafting = new NativeCraftingBench(this), "native-ready", "native-menu-input");
            }
            modules.Start("unity-console", () =>
                _keyboard!.Console = Console = new NativeConsole(_log, _framework.Console, _framework.Input), "native-menu-input", "unity-keyboard");
            integrations.Start("native-console-god", false, GodModePatches.Describe, "unity-console", "native-ready");
            modules.Start("console-commands", () =>
            {
                ConsoleCommands = new NativeConsoleCommands(this, _framework);
                return null;
            }, "unity-console");
            modules.Start("unity-options", () => Options = new NativeOptions(_framework), "configuration", "localization");
            integrations.Start("native-options", false, NativeOptionsPatches.Describe, "unity-options");
        }
    }
}
