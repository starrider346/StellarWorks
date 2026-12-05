using StellarWorks.Configuration;
using StellarWorks.Core;
using TMPro;
using UI.Common;
using UI.Options;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeOptions : IDisposable
    {
        private readonly Framework _framework;
        private readonly NativeBindingCapture _capture = new();
        private GameObject? _selector;
        private GameObject? _content;
        private SelectorEntries? _entries;
        private NativeSettingsPanel? _settings;
        private NativeKeybindingsPanel? _keybindings;
        private double _nextRefresh;
        private bool _settingsFailed;
        private bool _keybindingsFailed;

        internal NativeOptions(Framework framework)
        {
            if (Application.isBatchMode || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                throw new InvalidOperationException("The local process has no graphical presentation.");
            }
            _framework = framework;
        }

        internal bool IsOpen => _selector != null && _selector.activeInHierarchy;
        internal bool CapturingBinding => _capture.BlocksInput;

        internal void ObserveSelector(GameObject selector)
        {
            if (selector == null || selector == _selector || selector.name != "OptionsSelectorCanvas" ||
                !selector.TryGetComponent<SelectorMenu>(out _))
            {
                return;
            }

            _entries?.Dispose();
            _entries = null;
            _selector = selector;
            if (_settingsFailed)
            {
                return;
            }
            try
            {
                var pages = SettingsPage.Available(_framework);
                if (pages.Length > 0)
                {
                    _entries = new SelectorEntries(selector, pages);
                }
            }
            catch (Exception error)
            {
                FailSettings(error);
            }
        }

        internal void OpenContent(MenuButtonElement button, GameObject menu)
        {
            if (menu == null)
            {
                return;
            }
            if (!_settingsFailed && button.TryGetComponent<ModSettingsEntry>(out var entry))
            {
                try
                {
                    CloseContent();
                    _settings = new NativeSettingsPanel(_framework, menu, entry.Page!, entry.Style!);
                    _content = menu;
                    menu.SetActive(true);
                }
                catch (Exception error)
                {
                    FailSettings(error);
                }
            }
            else if (!_keybindingsFailed && menu.name == "OptionsMenuKeybindings" && _framework.Input.Actions.Any())
            {
                try
                {
                    CloseContent();
                    _keybindings = new NativeKeybindingsPanel(_framework, _capture, menu);
                    _content = menu;
                }
                catch (Exception error)
                {
                    FailKeybindings(error);
                }
            }
        }

        internal void Update()
        {
            _capture.CheckFocus();
            if (_content == null && (_settings != null || _keybindings != null))
            {
                CloseContent();
            }
            if (_selector == null && _entries != null)
            {
                _entries.Dispose();
                _entries = null;
            }
            var now = Time.unscaledTimeAsDouble;
            if (now < _nextRefresh)
            {
                return;
            }
            _nextRefresh = now + .25;
            if (_settings is { Root: var settingsRoot } && settingsRoot != null)
            {
                try
                {
                    _settings.Refresh();
                }
                catch (Exception error)
                {
                    FailSettings(error);
                }
            }
            if (_keybindings is { Root: var bindingsRoot } && bindingsRoot != null)
            {
                try
                {
                    _keybindings.Refresh();
                }
                catch (Exception error)
                {
                    FailKeybindings(error);
                }
            }
        }

        internal void CancelCapture() => _capture.Cancel();

        internal void ResetModBindings()
        {
            _capture.Cancel();
            _framework.Input.ResetBindings();
            _keybindings?.RefreshAfterReset();
        }

        internal void NativeContentClosing(GameObject menu)
        {
            if (menu != null && _content == menu)
            {
                CloseContent();
            }
        }

        private void CloseContent()
        {
            _content = null;
            _settings?.Close();
            _settings = null;
            _keybindings?.Close();
            _keybindings = null;
        }

        private void FailSettings(Exception error)
        {
            _settingsFailed = true;
            if (_settings != null)
            {
                CloseContent();
            }
            _framework.Log($"Could not mount StellarWorks settings in native Options. {error}");
        }

        private void FailKeybindings(Exception error)
        {
            _keybindingsFailed = true;
            if (_keybindings != null)
            {
                CloseContent();
            }
            _framework.Log($"Could not mount StellarWorks keybindings in native Options. {error}");
        }

        internal void EndSession()
        {
            CloseContent();
            _entries?.Dispose();
            _entries = null;
            _selector = null;
        }

        public void Dispose() => EndSession();

        private sealed class SelectorEntries : IDisposable
        {
            private readonly VerticalLayoutGroup _stockLayout;
            private readonly RectTransform _viewport;
            private readonly bool _stockEnabled;
            private readonly List<MovedButton> _moved = new();

            internal SelectorEntries(GameObject root, SettingsPage[] pages)
            {
                _stockLayout = root.GetComponent<VerticalLayoutGroup>() ??
                    throw new InvalidDataException("The stock Options selector has no vertical layout.");
                _stockEnabled = _stockLayout.enabled;
                var stock = root.GetComponentsInChildren<MenuButtonElement>(true)
                    .Where(button => button.submenu != null && button.transform.parent == root.transform).ToArray();
                var video = stock.Select(button => button.submenu).FirstOrDefault(menu => menu.name == "OptionsMenuVideo");
                var gameplay = stock.Select(button => button.submenu).FirstOrDefault(menu => menu.name == "OptionsMenuGameplay");
                var template = stock.FirstOrDefault();
                var source = template != null ? template.GetComponent<Button>() : null;
                if (source == null || video == null || gameplay == null)
                {
                    throw new InvalidDataException("The stock Options selector does not contain the expected pages.");
                }
                var style = OptionsStyle.From(source, video, gameplay);

                _viewport = OptionsLayout.Rect("StellarWorks Options list", root.transform, active: false);
                try
                {
                    var list = OptionsLayout.Scroll(_viewport, out var scroll);
                    var layout = OptionsLayout.Column(list, _stockLayout.spacing, _stockLayout.padding);
                    layout.childAlignment = _stockLayout.childAlignment;
                    layout.childControlWidth = _stockLayout.childControlWidth;
                    layout.childControlHeight = _stockLayout.childControlHeight;
                    layout.childForceExpandWidth = _stockLayout.childForceExpandWidth;
                    var templates = OptionsLayout.Rect("Mod page templates", _viewport, active: false);
                    var divider = OptionsLayout.Rect("Mod settings divider", list);
                    OptionsLayout.Size(divider, height: 22);
                    var stripe = OptionsLayout.Rect("Rule", divider);
                    stripe.anchorMin = new Vector2(.1f, .5f);
                    stripe.anchorMax = new Vector2(.9f, .5f);
                    stripe.sizeDelta = new Vector2(0, 2);
                    var graphic = stripe.gameObject.AddComponent<Image>();
                    graphic.color = new Color(1, 1, 1, .35f);
                    graphic.raycastTarget = false;

                    foreach (var page in pages)
                    {
                        var entry = OptionsLayout.CloneVisual(template!, list, navigationButton: true);
                        entry.name = "StellarWorks Options " + page.Owner;
                        var label = entry.GetComponentInChildren<TMP_Text>(true);
                        label.richText = false;
                        label.text = page.Owner;
                        label.enableAutoSizing = true;
                        label.fontSizeMin = 14;
                        entry.submenu = OptionsLayout.Rect("Mod settings " + page.Owner, templates, active: false).gameObject;
                        var link = entry.gameObject.AddComponent<ModSettingsEntry>();
                        (link.Page, link.Style) = (page, style);
                        var click = entry.GetComponent<Button>();
                        click.onClick.AddListener(entry.OpenMenu);
                        OptionsLayout.Reveal(click, scroll);
                        entry.gameObject.SetActive(true);
                    }

                    var originals = stock.Select(button => (Button: button, Index: button.transform.GetSiblingIndex())).ToArray();
                    _stockLayout.enabled = false;
                    for (var index = 0; index < originals.Length; index++)
                    {
                        var (button, originalIndex) = originals[index];
                        var focus = OptionsLayout.Reveal(button.GetComponent<Button>(), scroll);
                        _moved.Add(new MovedButton(button.transform, originalIndex, focus));
                        button.transform.SetParent(list, false);
                        button.transform.SetSiblingIndex(index);
                    }
                    _viewport.gameObject.SetActive(true);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                if (_stockLayout != null)
                {
                    foreach (var moved in _moved)
                    {
                        if (moved.Transform == null)
                        {
                            continue;
                        }
                        moved.Focus.Scroll = null;
                        Object.Destroy(moved.Focus);
                        moved.Transform.SetParent(_stockLayout.transform, false);
                        moved.Transform.SetSiblingIndex(moved.Index);
                    }
                    _stockLayout.enabled = _stockEnabled;
                }
                _moved.Clear();
                if (_viewport != null)
                {
                    OptionsLayout.Destroy(_viewport.gameObject);
                }
            }

            private sealed record MovedButton(Transform Transform, int Index, OptionsScrollFocus Focus);
        }
    }

    internal sealed class ModSettingsEntry : MonoBehaviour
    {
        internal SettingsPage? Page;
        internal OptionsStyle? Style;
    }
}
