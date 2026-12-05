using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class ResearchTreeStyle
    {
        internal static readonly Color Background = new Color32(11, 19, 29, 255);
        internal static readonly Color Panel = new Color32(19, 29, 41, 255);
        internal static readonly Color Surface = new Color32(30, 45, 60, 255);
        internal static readonly Color Border = new Color32(54, 74, 91, 255);
        internal static readonly Color Foreground = new Color32(231, 239, 245, 255);
        internal static readonly Color Muted = new Color32(164, 185, 199, 255);
        internal static readonly Color Completed = new Color32(120, 210, 167, 255);
        internal readonly Color Accent;
        private readonly TMP_Text _sample;

        internal ResearchTreeStyle(TMP_Text sample, Color accent)
        {
            _sample = sample;
            Accent = Color.Lerp(new Color32(123, 221, 244, 255), accent, .25f);
            Accent.a = 1;
        }

        internal TMP_Text Label(string name, Transform parent, string text, float size, Color color, bool bold = false)
        {
            var label = OptionsLayout.Text(parent, _sample, text, size, bold);
            label.name = name;
            label.color = color;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return label;
        }

        internal Button Button(string name, Transform parent, string caption, UnityAction click)
        {
            var root = OptionsLayout.Rect(name, parent);
            var image = root.gameObject.AddComponent<Image>();
            image.color = Surface;
            var button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = ControlColors();
            button.onClick.AddListener(click);

            var label = Label("Label", root, caption, 14, Foreground, bold: true);
            label.alignment = TextAlignmentOptions.Center;
            Fill(label.rectTransform, left: 7, right: 7);
            return button;
        }

        internal static ColorBlock ControlColors()
        {
            var colors = ColorBlock.defaultColorBlock;
            colors.highlightedColor = colors.selectedColor = new Color(1.24f, 1.24f, 1.24f);
            colors.pressedColor = new Color(.76f, .89f, .97f);
            colors.disabledColor = Color.white;
            colors.fadeDuration = .08f;
            return colors;
        }

        internal static void Fill(RectTransform rect, float left = 0, float bottom = 0, float right = 0, float top = 0)
        {
            OptionsLayout.Stretch(rect);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        internal static void Pin(RectTransform rect, Vector2 corner, Vector2 size, Vector2 offset)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.sizeDelta = size;
            rect.anchoredPosition = offset;
        }

        internal static void Wrap(TMP_Text label)
        {
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Overflow;
            label.alignment = TextAlignmentOptions.TopLeft;
            OptionsLayout.Size(label).minHeight = label.fontSize * 1.3f;
        }
    }
}
