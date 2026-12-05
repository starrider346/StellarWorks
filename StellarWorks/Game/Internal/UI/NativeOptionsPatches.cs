using UI.Common;
using UI.Options;
using UnityEngine;

namespace StellarWorks.Game.Internal.UI
{
    internal static class NativeOptionsPatches
    {
        private static NativeOptions? Options => GameBootstrap.Current?.Options;

        internal static void Describe(PatchPlan plan)
        {
            var navigation = typeof(MenuNavigation);
            var owner = typeof(NativeOptionsPatches);
            PatchTargets.Field(navigation, "_currentSelectorAMenu", typeof(GameObject));
            PatchTargets.Field(navigation, "_currentMenu", typeof(GameObject));
            plan.Add(PatchTargets.Method(navigation, nameof(MenuNavigation.OpenMenu), typeof(void), typeof(MenuButtonElement)),
                owner, postfix: nameof(SelectorOpened));
            plan.Add(PatchTargets.Method(navigation, "InitMenu", typeof(void), typeof(MenuButtonElement)),
                owner, postfix: nameof(ContentOpened));
            plan.Add(PatchTargets.Method(navigation, "CloseCurrentMenu", typeof(void)),
                owner, prefix: nameof(ContentClosing));
            plan.Add(PatchTargets.Method(typeof(ControlKeybindInput), "StartRebinding", typeof(void)),
                owner, prefix: nameof(CancelModCapture));
            plan.Add(PatchTargets.Method(typeof(ResetKeybindsButton), nameof(ResetKeybindsButton.ResetKeybinds), typeof(void)),
                owner, postfix: nameof(ResetModBindings));
        }

        private static void SelectorOpened(GameObject ____currentSelectorAMenu) => Options?.ObserveSelector(____currentSelectorAMenu);
        private static void ContentOpened(MenuButtonElement __0, GameObject ____currentMenu) => Options?.OpenContent(__0, ____currentMenu);
        private static void ContentClosing(GameObject ____currentMenu) => Options?.NativeContentClosing(____currentMenu);
        private static void CancelModCapture() => Options?.CancelCapture();
        private static void ResetModBindings() => Options?.ResetModBindings();
    }
}
