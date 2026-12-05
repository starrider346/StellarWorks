using Ships.Cables.VisualObjects;
using Ships.Interface.Model.Parts.Common;
using TMPro;
using UI.Interaction;
using UnityEngine;
using UnityEngine.Localization.Components;

namespace StellarWorks.Game.Internal
{
    internal sealed class NativeSocketLabel : MonoBehaviour
    {
        [SerializeField] private string _label = string.Empty;

        internal string Value => _label;

        internal void SetLabel(string label) => _label = label;

        internal static void Describe(PatchPlan plan)
        {
            var tooltips = typeof(InteractionTooltipsActivator);
            PatchTargets.Field(tooltips, "_instantiatedCanvas", typeof(InteractionCanvas));
            plan.Add(PatchTargets.Method(tooltips, "OnSocketHover", typeof(void), typeof(IPartSocket)),
                typeof(NativeSocketLabel), postfix: nameof(AddLabel));
            plan.Add(PatchTargets.Method(tooltips, "OnPlugHover", typeof(void), typeof(IPartSocket)),
                typeof(NativeSocketLabel), postfix: nameof(AddLabel));
        }

        private static void AddLabel(IPartSocket __0, InteractionCanvas ____instantiatedCanvas)
        {
            if (__0 is not SocketInteractionObject socket || socket == null ||
                !socket.TryGetComponent<NativeSocketLabel>(out var label) || ____instantiatedCanvas == null)
            {
                return;
            }

            var wrapper = ____instantiatedCanvas.tipsWrapper;
            var prompt = wrapper.GetComponentInChildren<LocalizeStringEvent>()?.GetComponent<TextMeshProUGUI>();
            var row = new GameObject("Socket label", typeof(RectTransform));
            row.layer = wrapper.gameObject.layer;
            row.transform.SetParent(wrapper, false);
            row.transform.SetAsFirstSibling();
            var text = row.AddComponent<TextMeshProUGUI>();
            if (prompt != null)
            {
                text.font = prompt.font;
                text.fontSharedMaterial = prompt.fontSharedMaterial;
                text.fontSize = prompt.fontSize;
                text.fontStyle = prompt.fontStyle;
                text.color = prompt.color;
            }

            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.raycastTarget = false;
            text.richText = false;
            text.text = label.Value;
            text.rectTransform.sizeDelta = new Vector2(text.preferredWidth, text.preferredHeight);
        }
    }
}
