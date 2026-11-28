using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MelonLoader;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarStriderLib.Runtime
{
    internal sealed class ModOptionsPanel : MonoBehaviour
    {
        private readonly List<OptionBinding> _bindings = new();
        private readonly List<SliderListView> _sliderLists = new();

        internal sealed class Controls
        {
            internal readonly TMP_FontAsset Font;
            internal readonly Slider Slider;
            internal readonly TMP_InputField Input;
            internal readonly Toggle Toggle;
            internal readonly TMP_Dropdown Dropdown;

            internal Controls(TMP_FontAsset font, Slider slider, TMP_InputField input, Toggle toggle, TMP_Dropdown dropdown)
            {
                Font = font;
                Slider = slider;
                Input = input;
                Toggle = toggle;
                Dropdown = dropdown;
            }
        }

        internal static void Build(RectTransform root, ModOptionsCategory category, Controls controls)
        {
            root.gameObject.SetActive(false);
            try
            {
                var panel = root.gameObject.AddComponent<ModOptionsPanel>();
                OptionsLayout.Stretch(root);
                var content = OptionsLayout.Scroll(root, out var scroll);
                var layout = content.GetComponent<VerticalLayoutGroup>();
                layout.padding = new RectOffset(52, 52, 34, 24);
                layout.spacing = 14;
                Text(content, category.Label, controls.Font, 62, 88).fontStyle = FontStyles.Bold;
                foreach (var entry in category.Options)
                {
                    if (entry is ConfigOption option)
                        panel.AddOption(content, scroll, category.Config, option, controls);
                    else if (entry is OptionsContent display)
                        AddContent(content, display, controls.Font);
                    else if (entry is OptionsSliderList sliders)
                        panel._sliderLists.Add(new SliderListView(content, scroll, controls, sliders));
                }
                panel.Update();
            }
            finally
            {
                root.gameObject.SetActive(true);
            }
        }

        private static void AddContent(RectTransform content, OptionsContent display, TMP_FontAsset font)
        {
            if (display.Kind == OptionsContentKind.Divider)
            {
                var divider = OptionsLayout.Element("Divider", content);
                divider.gameObject.AddComponent<LayoutElement>().minHeight = 3;
                var line = divider.gameObject.AddComponent<Image>();
                line.color = new Color(1f, 1f, 1f, .35f);
                line.raycastTarget = false;
                return;
            }

            var (size, height) = display.Kind switch
            {
                OptionsContentKind.Header => (50, 62),
                OptionsContentKind.Subheader => (40, 50),
                _ => (34, 0)
            };
            var text = Text(content, display.Text, font, size, height);
            text.name = display.Kind.ToString();
            text.textWrappingMode = TextWrappingModes.Normal;
            if (display.Kind == OptionsContentKind.Paragraph)
            {
                text.alignment = TextAlignmentOptions.TopLeft;
                text.color = new Color(1f, 1f, 1f, .82f);
                text.lineSpacing = 5;
            }
            else
            {
                text.fontStyle = FontStyles.Bold;
            }
        }

        private void Update()
        {
            foreach (var sliders in _sliderLists)
                sliders.Refresh();
            RefreshInteractivity();
        }

        private void RefreshInteractivity()
        {
            foreach (var binding in _bindings)
            {
                binding.RefreshInteractivity();
            }
        }

        private void AddOption(RectTransform content, ScrollRect scroll, ModConfig config, ConfigOption option,
            Controls controls)
        {
            var row = CreateOptionRow(content, option.Setting.Id, option.Label, controls.Font, out _, out var fields);
            var status = Text(content, "", controls.Font, 32, 44);
            status.gameObject.name = option.Setting.Id + " Status";
            status.color = new Color(1f, .55f, .38f);
            status.gameObject.SetActive(false);
            var binding = new OptionBinding(config, option, status, row.gameObject.AddComponent<CanvasGroup>(),
                RefreshInteractivity);

            Selectable field = option.Control switch
            {
                ConfigControl.Slider => AddSlider(fields, binding, controls),
                ConfigControl.Text or ConfigControl.Number => AddInput(fields, binding, controls.Input),
                ConfigControl.Toggle => AddToggle(fields, binding, controls.Toggle),
                ConfigControl.Dropdown => AddDropdown(fields, binding, controls.Dropdown),
                _ => throw new ArgumentOutOfRangeException()
            };
            binding.Field = field;
            _bindings.Add(binding);
            field.name = option.Control.ToString();
            field.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            OptionsLayout.RevealWhenSelected(field.gameObject, scroll);
            field.gameObject.SetActive(true);
        }

        private static RectTransform CreateOptionRow(Transform content, string id, string title, TMP_FontAsset font,
            out TextMeshProUGUI label, out RectTransform fields)
        {
            var row = OptionsLayout.Element(id, content);
            var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 16;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            label = Text(row, title, font, 44, 66);
            label.GetComponent<LayoutElement>().flexibleWidth = 1;

            fields = OptionsLayout.Element("Control", row);
            var fieldSize = fields.gameObject.AddComponent<LayoutElement>();
            fieldSize.minWidth = 220;
            fieldSize.preferredWidth = 480;
            var fieldLayout = fields.gameObject.AddComponent<HorizontalLayoutGroup>();
            fieldLayout.spacing = 12;
            fieldLayout.childAlignment = TextAnchor.MiddleLeft;
            fieldLayout.childControlWidth = true;
            fieldLayout.childControlHeight = true;
            fieldLayout.childForceExpandWidth = false;
            fieldLayout.childForceExpandHeight = false;

            return row;
        }

        private static TextMeshProUGUI Text(Transform parent, string value, TMP_FontAsset font, int size, int height)
        {
            var rect = OptionsLayout.Element("Label", parent);
            rect.gameObject.AddComponent<LayoutElement>().minHeight = height;
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            text.font = font;
            text.fontSize = size;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.richText = false;
            text.raycastTarget = false;
            text.text = value;
            return text;
        }

        private static T CloneControl<T>(T donor, Transform parent, float minWidth, float preferredWidth, float height)
            where T : Selectable
        {
            var control = Object.Instantiate(donor, parent, false);
            control.gameObject.SetActive(false);
            var element = control.GetComponent<LayoutElement>() ?? control.gameObject.AddComponent<LayoutElement>();
            element.minWidth = minWidth;
            element.preferredWidth = preferredWidth;
            element.minHeight = height;
            return control;
        }

        private static Slider AddSlider(Transform row, OptionBinding binding, Controls controls)
        {
            var wholeNumbers = binding.Option.Setting.Type == typeof(int);
            var slider = AddSlider(row, controls, (float)binding.Option.Min.Value, (float)binding.Option.Max.Value,
                wholeNumbers, "", value => binding.Commit(wholeNumbers ? (object)Mathf.RoundToInt(value) : value),
                out var restore, out _);
            binding.RestoreWith(restore);
            return slider;
        }

        private static Slider AddSlider(Transform row, Controls controls, float min, float max, bool wholeNumbers,
            string suffix, Action<float> commit, out Action<object> restore, out OptionsSliderEdit edit)
        {
            var slider = CloneControl(controls.Slider, row, 104, 344, 64);
            LayoutSlider(slider);
            var readout = Text(row, "", controls.Font, 40, 64);
            var readoutSize = readout.GetComponent<LayoutElement>();
            readoutSize.minWidth = 104;
            readoutSize.preferredWidth = 124;
            readout.alignment = TextAlignmentOptions.MidlineRight;
            readout.textWrappingMode = TextWrappingModes.NoWrap;
            readout.enableAutoSizing = true;
            readout.fontSizeMin = 16;
            readout.fontSizeMax = 40;
            slider.onValueChanged = new Slider.SliderEvent();
            slider.minValue = min;
            slider.maxValue = max;
            slider.wholeNumbers = wholeNumbers;
            edit = slider.gameObject.AddComponent<OptionsSliderEdit>();
            edit.Initialize(slider, commit);
            slider.onValueChanged.AddListener(value => readout.text = Format(value) + suffix);
            restore = value =>
            {
                slider.SetValueWithoutNotify(Convert.ToSingle(value));
                readout.text = Format(value) + suffix;
            };
            return slider;
        }

        private static void LayoutSlider(Slider slider)
        {
            var background = slider.transform.Find("Background") as RectTransform;
            var fillArea = slider.fillRect?.parent as RectTransform;
            var handleArea = slider.handleRect?.parent as RectTransform;
            if (background == null || fillArea == null || handleArea == null) return;

            // The audio prefab's tick marks are positioned for its original width.
            foreach (Transform child in slider.transform)
            {
                if (child.name.StartsWith("Step", StringComparison.Ordinal)) child.gameObject.SetActive(false);
            }

            CenterTrack(background, 12);
            CenterTrack(fillArea, 12);
            CenterTrack(handleArea, 1);
            slider.handleRect.localScale *= .8f;

            if (!slider.TryGetComponent<Graphic>(out _))
            {
                var hitArea = slider.gameObject.AddComponent<Image>();
                hitArea.color = Color.clear;
                hitArea.canvasRenderer.cullTransparentMesh = false;
            }

            static void CenterTrack(RectTransform rect, float height)
            {
                const float horizontalInset = 24;
                rect.anchorMin = new Vector2(0, .5f);
                rect.anchorMax = new Vector2(1, .5f);
                rect.sizeDelta = new Vector2(-2 * horizontalInset, height);
                rect.anchoredPosition = Vector2.zero;
            }
        }

        private static TMP_InputField AddInput(Transform row, OptionBinding binding, TMP_InputField donor)
        {
            var input = CloneControl(donor, row, 220, 480, 66);
            input.onValueChanged = new TMP_InputField.OnChangeEvent();
            input.onEndEdit = new TMP_InputField.SubmitEvent();
            input.onSubmit = new TMP_InputField.SubmitEvent();
            input.contentType = TMP_InputField.ContentType.Standard;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterLimit = 0;
            input.onValidateInput = null;
            input.readOnly = false;
            input.richText = false;
            binding.RestoreWith(value => input.SetTextWithoutNotify(Format(value)));
            input.onEndEdit.AddListener(text =>
            {
                if (input.wasCanceled)
                {
                    binding.Restore();
                    return;
                }
                var value = binding.Option.Control == ConfigControl.Text ? text : ParseNumber(text, binding.Option.Setting.Type);
                binding.Commit(value);
            });
            return input;
        }

        private static Toggle AddToggle(Transform row, OptionBinding binding, Toggle donor)
        {
            var toggle = CloneControl(donor, row, 56, 56, 56);
            toggle.onValueChanged = new Toggle.ToggleEvent();
            toggle.group = null;
            binding.RestoreWith(value => toggle.SetIsOnWithoutNotify((bool)value));
            toggle.onValueChanged.AddListener(value => binding.Commit(value));
            return toggle;
        }

        private static TMP_Dropdown AddDropdown(Transform row, OptionBinding binding, TMP_Dropdown donor)
        {
            var dropdown = CloneControl(donor, row, 220, 480, 66);
            var choices = binding.Option.Choices;
            dropdown.onValueChanged = new TMP_Dropdown.DropdownEvent();
            dropdown.ClearOptions();
            dropdown.AddOptions(choices.Select(choice => choice.Label).ToList());
            dropdown.captionText.richText = false;
            dropdown.itemText.richText = false;
            binding.RestoreWith(value => dropdown.SetValueWithoutNotify(Array.FindIndex(choices, choice => choice.Value == (string)value)));
            dropdown.onValueChanged.AddListener(index => binding.Commit(choices[index].Value));
            return dropdown;
        }

        private static string Format(object value) => Convert.ToString(value, CultureInfo.CurrentCulture);

        private static object ParseNumber(string text, Type type)
        {
            var culture = CultureInfo.CurrentCulture;
            if (type == typeof(int))
                return int.TryParse(text, NumberStyles.Integer, culture, out var integer) ? integer : (object)null;
            if (type == typeof(float))
                return float.TryParse(text, NumberStyles.Float, culture, out var single) ? single : (object)null;
            return double.TryParse(text, NumberStyles.Float, culture, out var number) ? number : (object)null;
        }

        private sealed class SliderListView
        {
            private readonly RectTransform _root;
            private readonly ScrollRect _scroll;
            private readonly Controls _controls;
            private readonly OptionsSliderList _list;
            private readonly Dictionary<string, SliderRow> _rows = new(StringComparer.Ordinal);
            private readonly HashSet<string> _nextIds = new(StringComparer.Ordinal);
            private readonly List<string> _departed = new();
            private IReadOnlyList<ModOptionsSliderRow> _snapshot;
            private bool _providerFailed;

            internal SliderListView(RectTransform content, ScrollRect scroll, Controls controls, OptionsSliderList list)
            {
                _scroll = scroll;
                _controls = controls;
                _list = list;
                _root = OptionsLayout.Element(list.Heading, content);
                var layout = _root.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.childControlHeight = true;
                layout.childControlWidth = true;
                layout.childForceExpandHeight = false;
                layout.spacing = 14;
                AddContent(_root, new OptionsContent(OptionsContentKind.Subheader, list.Heading), controls.Font);
                _root.gameObject.SetActive(false);
            }

            internal void Refresh()
            {
                IReadOnlyList<ModOptionsSliderRow> snapshot;
                try
                {
                    snapshot = _list.GetRows() ?? throw new InvalidOperationException("The slider list returned null.");
                    if (ReferenceEquals(snapshot, _snapshot))
                    {
                        _providerFailed = false;
                        return;
                    }
                    _nextIds.Clear();
                    foreach (var row in snapshot)
                    {
                        if (row == null || !_nextIds.Add(row.Id))
                            throw new InvalidOperationException("Slider rows must have unique IDs.");
                    }
                    _providerFailed = false;
                }
                catch (Exception error)
                {
                    if (!_providerFailed)
                        MelonLogger.Warning($"Could not refresh slider list {_list.Heading}. {error.Message}");
                    _providerFailed = true;
                    return;
                }

                _departed.Clear();
                foreach (var existing in _rows.Keys)
                {
                    if (!_nextIds.Contains(existing)) _departed.Add(existing);
                }
                foreach (var id in _departed)
                {
                    _rows[id].Remove();
                    _rows.Remove(id);
                }

                for (var i = 0; i < snapshot.Count; i++)
                {
                    var row = snapshot[i];
                    if (!_rows.TryGetValue(row.Id, out var view))
                    {
                        view = new SliderRow(_root, _scroll, _controls, _list, row);
                        _rows.Add(row.Id, view);
                    }
                    view.Refresh(row, i + 1);
                }
                _root.gameObject.SetActive(snapshot.Count > 0);
                _snapshot = snapshot;
            }

            private sealed class SliderRow
            {
                private readonly RectTransform _root;
                private readonly TextMeshProUGUI _label;
                private readonly TextMeshProUGUI _status;
                private readonly Slider _slider;
                private readonly OptionsSliderEdit _edit;
                private readonly Action<object> _restore;
                private ModOptionsSliderRow _row;

                internal SliderRow(Transform parent, ScrollRect scroll, Controls controls, OptionsSliderList list,
                    ModOptionsSliderRow row)
                {
                    _root = OptionsLayout.Element(row.Id, parent);
                    var layout = _root.gameObject.AddComponent<VerticalLayoutGroup>();
                    layout.childControlWidth = true;
                    layout.childControlHeight = true;
                    layout.childForceExpandHeight = false;
                    CreateOptionRow(_root, "Setting", row.Label, controls.Font, out _label, out var fields);
                    _label.textWrappingMode = TextWrappingModes.NoWrap;
                    _label.overflowMode = TextOverflowModes.Ellipsis;
                    _status = Text(_root, "", controls.Font, 32, 44);
                    _status.color = new Color(1f, .55f, .38f);
                    _status.gameObject.SetActive(false);
                    _slider = AddSlider(fields, controls, list.Min, list.Max, true, list.Suffix,
                        value => Commit(Mathf.RoundToInt(value)), out _restore, out _edit);
                    _slider.name = "Slider";
                    _slider.navigation = new Navigation { mode = Navigation.Mode.Automatic };
                    OptionsLayout.RevealWhenSelected(_slider.gameObject, scroll);
                    _slider.gameObject.SetActive(true);
                }

                internal void Refresh(ModOptionsSliderRow row, int siblingIndex)
                {
                    _row = row;
                    _label.text = row.Label;
                    _root.SetSiblingIndex(siblingIndex);
                    if (!_edit.IsPending) Restore();
                }

                internal void Remove()
                {
                    _edit.Cancel();
                    var events = EventSystem.current;
                    if (events != null && events.currentSelectedGameObject == _slider.gameObject)
                        events.SetSelectedGameObject(null);
                    _root.gameObject.SetActive(false);
                    Object.Destroy(_root.gameObject);
                }

                private void Commit(int value)
                {
                    var message = "";
                    try
                    {
                        _row.SetValue(value);
                    }
                    catch (Exception error)
                    {
                        MelonLogger.Warning($"Could not save slider {_row.Id}. {error.Message}");
                        message = "Could not save this setting.";
                    }
                    if (Restore())
                    {
                        _status.text = message;
                        _status.gameObject.SetActive(message.Length > 0);
                    }
                }

                private bool Restore()
                {
                    try
                    {
                        _restore(Mathf.Clamp(_row.GetValue(), (int)_slider.minValue, (int)_slider.maxValue));
                        if (!_slider.interactable) _status.gameObject.SetActive(false);
                        _slider.interactable = true;
                        return true;
                    }
                    catch (Exception error)
                    {
                        if (_slider.interactable)
                            MelonLogger.Warning($"Could not read slider {_row.Id}. {error.Message}");
                        _slider.interactable = false;
                        _status.text = "Could not read this setting.";
                        _status.gameObject.SetActive(true);
                        return false;
                    }
                }
            }
        }

        private sealed class OptionBinding
        {
            internal readonly ConfigOption Option;
            internal Selectable Field;

            private readonly ModConfig _config;
            private readonly TextMeshProUGUI _status;
            private readonly CanvasGroup _row;
            private readonly Action _refreshPanel;
            private Action<object> _restore;
            private bool _enabled = true;
            private bool _conditionFailed;

            internal OptionBinding(ModConfig config, ConfigOption option, TextMeshProUGUI status, CanvasGroup row,
                Action refreshPanel)
            {
                _config = config;
                Option = option;
                _status = status;
                _row = row;
                _refreshPanel = refreshPanel;
            }

            internal void RefreshInteractivity()
            {
                if (Field == null) return;
                var enabled = EvaluateCondition();
                if (enabled == _enabled) return;

                _enabled = enabled;
                if (!enabled && Field is TMP_InputField input && input.isFocused)
                    input.DeactivateInputField(clearSelection: true);
                Field.interactable = enabled;
                _row.alpha = enabled ? 1f : .5f;
                _row.blocksRaycasts = enabled;
                if (!enabled)
                {
                    if (Field.TryGetComponent<OptionsSliderEdit>(out var slider)) slider.Cancel();
                    if (Field is TMP_Dropdown dropdown && dropdown.IsExpanded) dropdown.Hide();
                    if (_status != null) _status.gameObject.SetActive(false);
                }
                Restore();
            }

            private bool EvaluateCondition()
            {
                try
                {
                    var enabled = Option.EnabledWhen?.Invoke() ?? true;
                    _conditionFailed = false;
                    return enabled;
                }
                catch (Exception error)
                {
                    if (!_conditionFailed)
                        MelonLogger.Warning($"Could not evaluate whether {_config.Key(Option.Setting.Id)} is enabled. {error.Message}");
                    _conditionFailed = true;
                    return false;
                }
            }

            internal void RestoreWith(Action<object> restore)
            {
                _restore = restore;
                Restore();
            }

            internal void Restore()
            {
                if (_status != null) _restore(_config.Get(Option.Setting));
            }

            internal void Commit(object value)
            {
                RefreshInteractivity();
                if (!_enabled)
                {
                    Restore();
                    return;
                }

                var message = "";
                try
                {
                    _config.Set(Option.Setting, value);
                }
                catch (ArgumentException)
                {
                    message = "Enter a valid value within the allowed range.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    MelonLogger.Warning($"Could not save {_config.Key(Option.Setting.Id)}. {error.Message}");
                    message = "Could not save this setting.";
                }

                if (_status == null) return;
                Restore();
                _status.text = message;
                _status.gameObject.SetActive(message.Length > 0);
                _refreshPanel();
            }
        }
    }

    internal sealed class OptionsSliderEdit : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDeselectHandler,
        ISubmitHandler
    {
        private Slider _slider;
        private Action<float> _commit;
        private bool _pending;
        private bool _pointerDown;

        internal void Initialize(Slider slider, Action<float> commit)
        {
            _slider = slider;
            _commit = commit;
            slider.onValueChanged.AddListener(_ => _pending = true);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left) _pointerDown = true;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            _pointerDown = false;
            Commit();
        }

        public void OnDeselect(BaseEventData eventData)
        {
            if (!_pointerDown) Commit();
        }

        public void OnSubmit(BaseEventData eventData) => Commit();

        internal bool IsPending => _pending;

        internal void Cancel()
        {
            _pointerDown = false;
            _pending = false;
        }

        private void OnDisable()
        {
            _pointerDown = false;
            Commit();
        }

        private void Commit()
        {
            if (!_pending || _slider == null) return;
            _pending = false;
            _commit(_slider.value);
        }
    }
}
