using System.Runtime.CompilerServices;
using FishNet.Connection;
using Items.Model;
using Items.Services;
using Managers.Server.Services;
using Research;
using Research.Interface.Services;
using Research.Interface.Values;
using StellarWorks.Game.Internal.UI;
using TMPro;
using UI.Research;
using UnityEngine;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal
{
    internal static class ItemAndResearchPatches
    {
        internal static void DescribeItems(PatchPlan plan)
        {
            PatchTargets.Field(typeof(ItemSettings), nameof(ItemSettings.id), typeof(uint));
            PatchTargets.Field(typeof(ItemSettings), nameof(ItemSettings.maxStackSize), typeof(byte));
            PatchTargets.Field(typeof(ItemSettings), nameof(ItemSettings.isFluid), typeof(bool));
            PatchTargets.Field(typeof(ItemSettings), nameof(ItemSettings.isGas), typeof(bool));
            NativeContent.ValidateItemListFields();
            plan.Add(PatchTargets.Method(typeof(ItemSettingsList), nameof(ItemSettingsList.GetItemSettingsById),
                typeof(ItemSettings), typeof(uint)), typeof(ItemAndResearchPatches), prefix: nameof(ItemLookup));
            plan.Add(PatchTargets.Method(typeof(ItemThumbnailTextureCache), nameof(ItemThumbnailTextureCache.GetThumbnail),
                typeof(Texture2D), typeof(uint)), typeof(ItemAndResearchPatches), prefix: nameof(ItemThumbnail));
        }

        internal static void DescribeResearch(PatchPlan plan)
        {
            PatchTargets.Field(typeof(ResearchNetworkService), "state", typeof(ResearchNetworkedState));
            PatchTargets.Field(typeof(ResearchSettings), nameof(ResearchSettings.id), typeof(ushort));
            PatchTargets.Field(typeof(ResearchSettings), nameof(ResearchSettings.requirements), typeof(ResearchSettings[]));
            PatchTargets.Field(typeof(ResearchClientProxy), "researchSettingsList", typeof(ResearchSettingsList));
            var purchase = PatchTargets.Generated(typeof(ResearchNetworkService), "RpcLogic___ResearchTech_ServerRpc___",
                typeof(void), typeof(ushort), typeof(NetworkConnection));
            var code = PatchTargets.OriginalCode(purchase);
            var debitIndex = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(Players.TrackedPlayerServer),
                nameof(Players.TrackedPlayerServer.RemoveItemsFromInventory), typeof(void), typeof(IEnumerable<ItemDrop>)));
            var unlockIndex = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(ResearchNetworkedState),
                nameof(ResearchNetworkedState.ServerMarkResearchAsDone), typeof(void), typeof(ushort)));
            if (debitIndex >= unlockIndex)
            {
                throw new InvalidOperationException("The audited research debit and unlock ordering changed.");
            }

            plan.Add(purchase, typeof(ItemAndResearchPatches), prefix: nameof(CheckPrerequisites));
            plan.Add(PatchTargets.Method(typeof(ResearchSettingsList), nameof(ResearchSettingsList.GetResearchSettingById),
                typeof(ResearchSettings), typeof(ushort)), typeof(ItemAndResearchPatches), prefix: nameof(ResearchLookup));
            plan.Add(PatchTargets.Method(typeof(ResearchClientProxy), "Awake", typeof(void)),
                typeof(ItemAndResearchPatches), postfix: nameof(IncludeResearch));
        }

        internal static void DescribeResearchUi(PatchPlan plan)
        {
            PatchTargets.Field(typeof(ResearchInfo), "techName", typeof(TMP_Text));
            PatchTargets.Field(typeof(ResearchInfo), "contentTransform", typeof(Transform));
            plan.Add(PatchTargets.Method(typeof(ResearchInfo), nameof(ResearchInfo.Show), typeof(void), typeof(ResearchSettings)),
                typeof(ItemAndResearchPatches), postfix: nameof(ResearchInfoShown));
            PatchTargets.Field(typeof(ResearchCanvas), "_researchProvider", typeof(IResearchProvider));
            PatchTargets.Field(typeof(ResearchCanvas), "_buttons", typeof(List<ResearchSelectButton>));
            PatchTargets.Field(typeof(ResearchCanvas), "buttonsContainer", typeof(RectTransform));
            PatchTargets.Field(typeof(ResearchCanvas), "linesContainer", typeof(RectTransform));
            plan.Add(PatchTargets.Method(typeof(ResearchCanvas), "GenerateButtons", typeof(void)),
                typeof(ItemAndResearchPatches), prefix: nameof(ResearchTreeGenerating), postfix: nameof(ResearchTreeGenerated));
            ResearchTreePatches.Describe(plan);
        }

        private sealed class ResearchView
        {
            internal bool Generated;
            internal Vector2 Scroll;
        }

        private static readonly ConditionalWeakTable<ResearchCanvas, ResearchView> ResearchViews = new();

        private static void ResearchTreeGenerating(ResearchCanvas __instance, RectTransform ___buttonsContainer,
            IResearchProvider ____researchProvider)
        {
            var content = GameBootstrap.Current?.Definitions;
            if (content?.HasCustomResearch != true)
            {
                return;
            }
            var view = ResearchViews.GetValue(__instance, _ => new ResearchView());
            var scroll = ___buttonsContainer.GetComponentInParent<ScrollRect>();
            if (scroll != null)
            {
                view.Scroll = scroll.normalizedPosition;
            }
            content.RelayoutResearch(____researchProvider.Researches);
        }

        private static void ResearchTreeGenerated(ResearchCanvas __instance, RectTransform ___buttonsContainer,
            RectTransform ___linesContainer, List<ResearchSelectButton> ____buttons)
        {
            if (GameBootstrap.Current?.Definitions.HasCustomResearch != true || ____buttons.Count == 0)
            {
                return;
            }

            var rects = ____buttons.Select(button => (RectTransform)button.transform).ToArray();
            var positions = rects.Select(rect => rect.localPosition).ToArray();
            var minX = rects.Min(rect => rect.localPosition.x + rect.rect.xMin);
            var minY = rects.Min(rect => rect.localPosition.y + rect.rect.yMin);
            var maxX = rects.Max(rect => rect.localPosition.x + rect.rect.xMax);
            var maxY = rects.Max(rect => rect.localPosition.y + rect.rect.yMax);
            var offset = new Vector3(80 - minX, -80 - maxY, 0);
            var size = new Vector2(maxX - minX + 160, maxY - minY + 160);
            var topLeft = new Vector2(0, 1);
            ___buttonsContainer.anchorMin = ___buttonsContainer.anchorMax = topLeft;
            ___buttonsContainer.pivot = topLeft;
            ___buttonsContainer.sizeDelta = size;
            ___buttonsContainer.anchoredPosition = Vector2.zero;
            for (var index = 0; index < rects.Length; index++)
            {
                rects[index].anchorMin = rects[index].anchorMax = topLeft;
                rects[index].localPosition = positions[index] + offset;
            }

            ___linesContainer.anchorMin = ___linesContainer.anchorMax = topLeft;
            ___linesContainer.pivot = topLeft;
            ___linesContainer.sizeDelta = size;
            ___linesContainer.anchoredPosition = Vector2.zero;
            var scroll = ___buttonsContainer.GetComponentInParent<ScrollRect>();
            if (scroll == null)
            {
                return;
            }
            var view = ResearchViews.GetValue(__instance, _ => new ResearchView());
            scroll.horizontal = true;
            scroll.vertical = true;
            scroll.StopMovement();
            scroll.normalizedPosition = view.Generated ? view.Scroll : topLeft;
            view.Generated = true;
        }

        private static bool ItemLookup(ItemSettingsList __instance, uint __0, ref ItemSettings __result)
        {
            var content = GameBootstrap.Current?.Definitions;
            content?.IncludeItems(__instance);
            if (content?.TryCustomItem(__0, out var item) != true)
            {
                return true;
            }

            __result = item;
            return false;
        }

        private static bool ItemThumbnail(uint __0, ref Texture2D __result)
        {
            if (GameBootstrap.Current?.Definitions.TryCustomItem(__0, out var item) != true || item.icon == null)
            {
                return true;
            }

            __result = item.icon;
            return false;
        }

        private static void IncludeResearch(ResearchSettingsList ___researchSettingsList) =>
            GameBootstrap.Current?.Definitions.IncludeResearch(___researchSettingsList);

        private static bool ResearchLookup(ushort __0, ref ResearchSettings __result)
        {
            if (GameBootstrap.Current?.Definitions.TryCustomResearch(__0, out var setting) != true)
            {
                return true;
            }

            __result = setting;
            return false;
        }

        private static bool CheckPrerequisites(ushort __0, NetworkConnection __1, ResearchNetworkedState ___state)
        {
            var game = GameBootstrap.Current;
            if (game?.Definitions.TryCustomResearch(__0, out var setting) != true)
            {
                return true;
            }

            return game.World is { Authority: true, View.CanMutate: true } && __1 != null &&
                __1.IsAuthenticated && ___state != null && ___state.IsServerInitialized &&
                setting.requirements.All(requirement => ___state.IsResearched(requirement.id));
        }

        private static void ResearchInfoShown(ResearchInfo __instance, ResearchSettings __0, TMP_Text ___techName, Transform ___contentTransform)
        {
            if (ResearchTreePatches.DetailsShown(__instance, __0))
            {
                return;
            }
            const string detailsName = "StellarWorks Research Details";
            var details = ___contentTransform.Find(detailsName);
            var content = GameBootstrap.Current?.Definitions;
            if (content?.TryResearchDefinition(__0.id, out var technology) != true)
            {
                if (details != null)
                {
                    details.gameObject.SetActive(false);
                }
                return;
            }

            ___techName.text = content.ResearchTitle(technology);
            var description = content.Localized(technology.Id.Owner, technology.DescriptionKey, technology.Description);
            var recipeUnlocks = content.RecipeUnlockNames(technology);
            if (recipeUnlocks.Length != 0)
            {
                if (description.Length != 0)
                {
                    description += "\n\n";
                }
                description += ResearchInspector.RecipeUnlockHeading + "\n" + string.Join("\n", recipeUnlocks);
            }
            var icon = content.ResearchIcon(technology);
            if (details == null)
            {
                var root = new GameObject(detailsName, typeof(RectTransform), typeof(VerticalLayoutGroup));
                ConfigureDetailsLayout(root.GetComponent<VerticalLayoutGroup>());
                details = root.transform;
                details.SetParent(___contentTransform, false);

                var image = new GameObject("Icon", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
                image.transform.SetParent(details, false);
                image.GetComponent<RawImage>().raycastTarget = false;
                image.GetComponent<LayoutElement>().preferredHeight = 42;
                image.GetComponent<LayoutElement>().preferredWidth = 42;
                var label = new GameObject("Description", typeof(RectTransform), typeof(TextMeshProUGUI));
                label.transform.SetParent(details, false);
                var text = label.GetComponent<TextMeshProUGUI>();
                text.font = ___techName.font;
                text.fontSize = ___techName.fontSize * .65f;
                text.color = ___techName.color;
                text.richText = false;
                text.raycastTarget = false;
            }

            details.SetSiblingIndex(___techName.transform.parent == ___contentTransform ? ___techName.transform.GetSiblingIndex() + 1 : 0);
            var imageView = details.GetChild(0).GetComponent<RawImage>();
            var textView = details.GetChild(1).GetComponent<TMP_Text>();
            imageView.texture = icon;
            imageView.gameObject.SetActive(icon != null);
            textView.text = description;
            textView.gameObject.SetActive(description.Length != 0);
            details.gameObject.SetActive(icon != null || description.Length != 0);

            static void ConfigureDetailsLayout(VerticalLayoutGroup layout)
            {
                layout.spacing = 5;
                layout.childControlHeight = true;
                layout.childControlWidth = true;
                layout.childForceExpandHeight = false;
                layout.childForceExpandWidth = false;
            }
        }
    }
}
