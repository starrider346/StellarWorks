using TMPro;
using UI.Common;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal static class OptionsLayout
    {
        internal static RectTransform Rect(string name, Transform parent, bool active = true)
        {
            var root = new GameObject(name, typeof(RectTransform));
            root.SetActive(active);
            root.transform.SetParent(parent, false);
            return (RectTransform)root.transform;
        }

        internal static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        internal static RectTransform Scroll(RectTransform viewport, out ScrollRect scroll)
        {
            Stretch(viewport);
            viewport.gameObject.AddComponent<RectMask2D>();
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            var content = Rect("Content", viewport);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = Vector2.zero;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 36;
            return content;
        }

        internal static VerticalLayoutGroup Column(RectTransform rect, float spacing, RectOffset? padding = null)
        {
            var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.padding = padding ?? new RectOffset();
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return layout;
        }

        internal static RectTransform Row(string name, Transform parent, float spacing = 18)
        {
            var rect = Rect(name, parent);
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = spacing;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            return rect;
        }

        internal static TMP_Text Text(Transform parent, TMP_Text sample, string value, float size, bool bold = false)
        {
            var text = Rect("Label", parent).gameObject.AddComponent<TextMeshProUGUI>();
            text.font = sample.font;
            text.fontSharedMaterial = sample.fontSharedMaterial;
            text.fontSize = size;
            text.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            text.color = sample.color;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.richText = false;
            text.raycastTarget = false;
            text.text = value;
            Size(text, height: size * 1.5f).flexibleWidth = 1;
            return text;
        }

        internal static LayoutElement Size(Component component, float width = -1, float height = -1)
        {
            var size = component.GetComponent<LayoutElement>() ?? component.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = width;
            size.preferredHeight = height;
            return size;
        }

        internal static T CloneVisual<T>(T source, Transform inactiveParent, bool navigationButton = false)
            where T : Component
        {
            var clone = Object.Instantiate(source, inactiveParent, false);
            foreach (var script in clone.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (script == null || (navigationButton && script is MenuButtonElement))
                {
                    continue;
                }
                var assembly = script.GetType().Assembly;
                if (script is EventTrigger || assembly != typeof(Selectable).Assembly && assembly != typeof(TMP_Text).Assembly)
                {
                    Object.DestroyImmediate(script);
                }
            }
            foreach (var button in clone.GetComponentsInChildren<Button>(true))
            {
                button.onClick = new Button.ButtonClickedEvent();
                button.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            }
            foreach (var toggle in clone.GetComponentsInChildren<Toggle>(true))
            {
                toggle.onValueChanged = new Toggle.ToggleEvent();
            }
            foreach (var field in clone.GetComponentsInChildren<TMP_InputField>(true))
            {
                field.onValueChanged = new TMP_InputField.OnChangeEvent();
                field.onEndEdit = new TMP_InputField.SubmitEvent();
                field.onSubmit = new TMP_InputField.SubmitEvent();
                field.onSelect = new TMP_InputField.SelectionEvent();
                field.onDeselect = new TMP_InputField.SelectionEvent();
                field.onValidateInput = null;
                field.richText = false;
            }
            foreach (var dropdown in clone.GetComponentsInChildren<TMP_Dropdown>(true))
            {
                dropdown.onValueChanged = new TMP_Dropdown.DropdownEvent();
            }
            return clone;
        }

        internal static Button Button(Button source, Transform parent, ScrollRect scroll, string caption, UnityAction click,
            float width = 150)
        {
            var button = CloneVisual(source, parent);
            button.name = caption;
            var text = button.GetComponentInChildren<TMP_Text>(true) ??
                throw new InvalidDataException("The stock Options button has no label.");
            foreach (var arrow in button.GetComponentsInChildren<Graphic>(true))
            {
                if (arrow.name.Contains("Arrow") && arrow != button.targetGraphic)
                {
                    arrow.gameObject.SetActive(false);
                }
            }
            text.richText = false;
            text.text = caption;
            text.enableAutoSizing = true;
            text.fontSizeMin = 15;
            text.fontSizeMax = 34;
            Size(button, width, 56);
            button.onClick.AddListener(click);
            Reveal(button, scroll);
            button.gameObject.SetActive(true);
            return button;
        }

        internal static OptionsScrollFocus Reveal(Selectable control, ScrollRect scroll)
        {
            var focus = control.gameObject.AddComponent<OptionsScrollFocus>();
            focus.Scroll = scroll;
            return focus;
        }

        internal static void Destroy(GameObject? root)
        {
            if (root == null)
            {
                return;
            }
            root.SetActive(false);
            Object.Destroy(root);
        }
    }

    internal sealed class OptionsScrollFocus : MonoBehaviour, ISelectHandler
    {
        internal ScrollRect? Scroll;

        public void OnSelect(BaseEventData eventData)
        {
            if (Scroll == null || Scroll.viewport == null || Scroll.content == null)
            {
                return;
            }
            var view = Scroll.viewport;
            var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(view, transform);
            var overflow = Scroll.content.rect.height - view.rect.height;
            if (overflow <= 0)
            {
                return;
            }
            if (bounds.max.y > view.rect.yMax)
            {
                Scroll.verticalNormalizedPosition += (bounds.max.y - view.rect.yMax) / overflow;
            }
            else if (bounds.min.y < view.rect.yMin)
            {
                Scroll.verticalNormalizedPosition -= (view.rect.yMin - bounds.min.y) / overflow;
            }
        }
    }
}
