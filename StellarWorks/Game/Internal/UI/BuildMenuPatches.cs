using global::Core.Values;
using UI.BuildMenu;
using UnityEngine;

namespace StellarWorks.Game.Internal.UI
{
    internal static class BuildMenuPatches
    {
        internal static void Describe(PatchPlan plan)
        {
            var menu = typeof(BuildMenu);
            PatchTargets.Field(menu, "tabButtonsContainer", typeof(Transform));
            PatchTargets.Field(menu, "tabPanelContainer", typeof(Transform));
            PatchTargets.Field(menu, "colorPalette", typeof(GameColorPalette));
            plan.Add(PatchTargets.Method(menu, "GenerateTabButtonsFromConfig", typeof(void)),
                typeof(BuildMenuPatches), postfix: nameof(WrapTabs));
            plan.Add(PatchTargets.Method(menu, "LoadTabPanel", typeof(void), typeof(int)),
                typeof(BuildMenuPatches), postfix: nameof(ScrollParts));
        }

        private static void WrapTabs(Transform ___tabButtonsContainer, Transform ___tabPanelContainer)
        {
            if (___tabButtonsContainer is RectTransform tabs && ___tabPanelContainer is RectTransform panel)
            {
                BuildMenuTabLayout.Attach(tabs, panel);
            }
        }

        private static void ScrollParts(Transform ___tabPanelContainer, GameColorPalette ___colorPalette)
        {
            if (___tabPanelContainer is RectTransform panel)
            {
                BuildMenuPartScroll.Attach(panel, ___colorPalette.uiLineColor);
            }
        }
    }
}
