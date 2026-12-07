using Core.Values;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class ResearchTreeStyle
    {
        private readonly TMP_Text _sample;
        private readonly Image? _frame, _controlFill, _controlBorder;

        internal Color Background { get; }
        internal Color Panel { get; }
        internal Color Surface { get; }
        internal Color Border { get; }
        internal Color Foreground { get; }
        internal Color Muted { get; }
        internal Color Completed { get; }
        internal Color Accent { get; }
        internal Color Selected { get; }
        internal Color CompletedBackground { get; }
        internal Color UnavailableBackground { get; }

        internal ResearchTreeStyle(TMP_Text sample, GameColorPalette palette, GameObject menu, Button purchase)
        {
            _sample = sample;
            _frame = menu.transform.Find("Border")?.GetComponent<Image>();
            _controlFill = purchase.transform.Find("Background")?.GetComponent<Image>();
            _controlBorder = purchase.transform.Find("Border")?.GetComponent<Image>();

            Background = palette.uiBackgroundColor;
            Accent = palette.uiLineColor;
            Selected = palette.uiSelectedButtonColor;
            CompletedBackground = palette.uiCompletedButtonBackgroundColor;
            UnavailableBackground = palette.uiUnavailableButtonBackgroundColor;
            Panel = Color.Lerp(Background, Selected, .10f);
            Surface = Color.Lerp(Background, Selected, .24f);
            Border = Color.Lerp(Background, Accent, .53f);
            Foreground = palette.uiTextColor;
            Muted = palette.uiTextColorUnavailable;
            Completed = palette.uiTextColorCompleted;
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
            var (image, _) = ControlImage(root);
            var button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = ControlColors();
            button.onClick.AddListener(click);

            var label = Label("Label", root, caption, 14, Foreground, bold: true);
            label.alignment = TextAlignmentOptions.Center;
            Fill(label.rectTransform, left: 7, right: 7);
            return button;
        }

        internal (Image Fill, Image? Contour) ControlImage(RectTransform root)
        {
            var image = AddImage(root, _controlFill, Surface);
            image.raycastTarget = true;
            if (_controlBorder == null || _controlBorder.sprite == null)
            {
                return (image, null);
            }
            var contour = OptionsLayout.Rect("Contour", root);
            Fill(contour);
            return (image, AddImage(contour, _controlBorder, Border));
        }

        internal void AddFrame(RectTransform root)
        {
            if (_frame != null && _frame.sprite != null)
            {
                var border = OptionsLayout.Rect("Research frame", root);
                Fill(border);
                AddImage(border, _frame, _frame.color).fillCenter = false;
            }
        }

        private static Image AddImage(RectTransform rect, Image? sample, Color tint)
        {
            var image = rect.gameObject.AddComponent<Image>();
            if (sample != null)
            {
                image.sprite = sample.sprite;
                image.type = sample.type;
                
                image.pixelsPerUnitMultiplier = sample.pixelsPerUnitMultiplier * 3;
            }
            image.color = tint;
            image.raycastTarget = false;
            return image;
        }

        internal static Color Opacity(Color color, float alpha) => new(color.r, color.g, color.b, alpha);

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
