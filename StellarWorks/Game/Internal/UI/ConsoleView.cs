using StellarWorks.Core;
using TMPro;
using UI.Common;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class ConsoleView : IDisposable
    {
        private static readonly Color PanelColor = new Color32(19, 28, 37, 250);
        private static readonly Color TextColor = new Color32(230, 241, 247, 255);
        private static readonly Color AccentColor = new Color32(140, 209, 231, 255);

        private readonly GameObject _root;
        private readonly Canvas _canvas;
        private readonly CanvasGroup _capture;
        private readonly RectTransform _panel;
        private readonly ScrollRect _scroll;
        private readonly RectTransform _output;
        private readonly TMP_FontAsset _font;
        private readonly List<TextMeshProUGUI> _rows = new();

        internal ConsoleMenu Menu { get; }
        internal TMP_InputField Input { get; }

        internal ConsoleView(Action close)
        {
            var font = TMP_Settings.defaultFontAsset;
            if (font == null)
            {
                font = UnityEngine.Object.FindFirstObjectByType<TMP_Text>()?.font;
            }
            if (font == null)
            {
                throw new InvalidOperationException("No TextMeshPro font is available for the command console.");
            }
            _font = font;

            _root = new GameObject("StellarWorks Command Console", typeof(RectTransform));
            _root.SetActive(false);
            try
            {
                _canvas = _root.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 1000;
                _root.AddComponent<HideableCanvas>();
                var scale = _root.AddComponent<CanvasScaler>();
                scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scale.referenceResolution = new Vector2(1280, 720);
                scale.matchWidthOrHeight = 1;
                _root.AddComponent<GraphicRaycaster>();
                _capture = _root.AddComponent<CanvasGroup>();
                _root.AddComponent<Image>().color = new Color(0, 0, 0, .15f);
                Menu = _root.AddComponent<ConsoleMenu>();
                Menu.CloseConsole = close;

                _panel = OptionsLayout.Rect("Console panel", _root.transform);
                _panel.anchorMin = new Vector2(0, .52f);
                _panel.anchorMax = Vector2.one;
                _panel.offsetMin = _panel.offsetMax = Vector2.zero;
                _panel.gameObject.AddComponent<Image>().color = PanelColor;

                var logArea = OptionsLayout.Rect("Console output area", _panel);
                logArea.anchorMin = Vector2.zero;
                logArea.anchorMax = Vector2.one;
                logArea.offsetMin = new Vector2(22, 64);
                logArea.offsetMax = new Vector2(-22, -14);
                logArea.gameObject.AddComponent<Image>().color = new Color32(11, 18, 26, 255);
                var viewport = OptionsLayout.Rect("Console output viewport", logArea);
                _output = OptionsLayout.Scroll(viewport, out _scroll);
                viewport.offsetMax = new Vector2(-14, 0);
                _scroll.verticalScrollbar = CreateScrollbar(logArea);
                _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
                _output.name = "Console output";
                OptionsLayout.Column(_output, 0, new RectOffset(12, 12, 8, 8));

                var prompt = Text("Console prompt", _panel, font, 18, AccentColor);
                prompt.text = ">";
                Anchor(prompt.rectTransform, y: 0, bottom: 14, top: 52, left: 22);
                var field = OptionsLayout.Rect("Console command", _panel);
                Anchor(field, y: 0, bottom: 14, top: 52, left: 44, right: 22);
                var fieldBackground = field.gameObject.AddComponent<Image>();
                fieldBackground.color = new Color32(34, 47, 59, 255);
                var inputViewport = OptionsLayout.Rect("Command text viewport", field);
                OptionsLayout.Stretch(inputViewport);
                inputViewport.offsetMin = new Vector2(10, 0);
                inputViewport.offsetMax = new Vector2(-10, 0);
                inputViewport.gameObject.AddComponent<RectMask2D>();
                var inputText = Text("Command text", inputViewport, font, 18, TextColor);
                OptionsLayout.Stretch(inputText.rectTransform);
                inputText.textWrappingMode = TextWrappingModes.NoWrap;
                Input = field.gameObject.AddComponent<TMP_InputField>();
                Input.targetGraphic = fieldBackground;
                Input.textViewport = inputViewport;
                Input.textComponent = inputText;
                Input.lineType = TMP_InputField.LineType.SingleLine;
                Input.characterLimit = 128;
                Input.richText = false;
                Input.onValidateInput = (_, _, character) => char.IsControl(character) || character == '`' ? '\0' : character;
                Input.navigation = new Navigation { mode = Navigation.Mode.None };
                Input.customCaretColor = true;
                Input.caretColor = AccentColor;
            }
            catch
            {
                OptionsLayout.Destroy(_root);
                throw;
            }
        }

        private static Scrollbar CreateScrollbar(RectTransform logArea)
        {
            var track = OptionsLayout.Rect("Console scrollbar", logArea);
            track.anchorMin = new Vector2(1, 0);
            track.anchorMax = Vector2.one;
            track.offsetMin = new Vector2(-12, 6);
            track.offsetMax = new Vector2(-3, -6);
            track.gameObject.AddComponent<Image>().color = PanelColor;

            var area = OptionsLayout.Rect("Sliding area", track);
            OptionsLayout.Stretch(area);
            var handle = OptionsLayout.Rect("Handle", area);
            OptionsLayout.Stretch(handle);
            var graphic = handle.gameObject.AddComponent<Image>();
            graphic.color = AccentColor;

            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.targetGraphic = graphic;
            scrollbar.handleRect = handle;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            return scrollbar;
        }

        private static TextMeshProUGUI Text(string name, Transform parent, TMP_FontAsset font, float size, Color color)
        {
            var text = OptionsLayout.Rect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.fontSize = size;
            text.color = color;
            text.richText = false;
            text.raycastTarget = false;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            return text;
        }

        private static void Anchor(RectTransform rect, float y, float bottom, float top, float left = 0, float right = 0)
        {
            rect.anchorMin = new Vector2(0, y);
            rect.anchorMax = new Vector2(1, y);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, top);
        }

        internal void Show()
        {
            _capture.blocksRaycasts = true;
            RestoreCanvas();
            _root.SetActive(true);
            Canvas.ForceUpdateCanvases();
        }

        internal void RestoreCanvas()
        {
            if (_canvas != null)
            {
                _canvas.enabled = true;
            }
        }

        internal void Reveal(float amount)
        {
            if (_root != null)
            {
                _panel.anchoredPosition = new Vector2(0, (1 - amount) * _panel.rect.height);
                _root.SetActive(amount > 0);
            }
        }

        internal void Focus()
        {
            if (!Input.isFocused)
            {
                Input.Select();
                Input.ActivateInputField();
            }
        }

        internal void SetInput(string value)
        {
            Input.SetTextWithoutNotify(value);
            Input.caretPosition = value.Length;
        }

        internal void SetOutput(ConsoleLine[] value)
        {
            var followOutput = _output.rect.height <= _scroll.viewport.rect.height || _scroll.verticalNormalizedPosition <= .001f;
            for (var index = 0; index < value.Length; index++)
            {
                if (index == _rows.Count)
                {
                    var label = Text("Console line", _output, _font, 17, TextColor);
                    label.alignment = TextAlignmentOptions.TopLeft;
                    label.parseCtrlCharacters = false;
                    _rows.Add(label);
                }
                var line = value[index];
                var row = _rows[index];
                row.text = line.Text.Length == 0 ? " " : line.Text;
                row.color = line.Color is { } color ? new Color32(color.Red, color.Green, color.Blue, 255) : TextColor;
            }
            Canvas.ForceUpdateCanvases();
            if (followOutput)
            {
                _scroll.verticalNormalizedPosition = 0;
            }
        }

        internal void ReleaseFocus(EventSystem? eventSystem, GameObject? previousSelection)
        {
            if (_root == null)
            {
                return;
            }
            _capture.blocksRaycasts = false;
            Input.DeactivateInputField();
            if (eventSystem != null && eventSystem == EventSystem.current &&
                (eventSystem.currentSelectedGameObject == Input.gameObject || eventSystem.currentSelectedGameObject == null))
            {
                eventSystem.SetSelectedGameObject(previousSelection != null && previousSelection.activeInHierarchy
                    ? previousSelection : null);
            }
        }

        public void Dispose()
        {
            if (Menu != null)
            {
                Menu.CloseConsole = null;
            }
            OptionsLayout.Destroy(_root);
        }
    }
}
