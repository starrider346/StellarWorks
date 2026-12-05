using StellarWorks.Core;
using StellarWorks.Input;
using TMPro;
using UI.Options;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeKeybindingsPanel
    {
        private readonly Framework _framework;
        private readonly NativeBindingCapture _capture;
        private readonly List<GameObject> _entries = new();
        private readonly List<BindingRow> _rows = new();
        private int _locale = -1;

        internal NativeKeybindingsPanel(Framework framework, NativeBindingCapture capture, GameObject menu)
        {
            (_framework, _capture) = (framework, capture);
            var scroll = menu.GetComponentsInChildren<ScrollRect>(true).SingleOrDefault(candidate =>
                candidate.content != null && candidate.content.GetComponentInChildren<ControlKeybindInput>(true) != null)
                ?? throw new InvalidDataException("The stock Keybindings list could not be resolved.");
            var content = scroll.content;
            var row = content.Find("Interact");
            var source = row != null ? row.Find("TextInput")?.GetComponent<Button>() : null;
            var name = row != null ? row.Find("Text (TMP)")?.GetComponent<TMP_Text>() : null;
            var category = content.Find("___Lever") as RectTransform;
            if (source == null || name == null || category == null || content.GetComponent<VerticalLayoutGroup>() == null)
            {
                throw new InvalidDataException("The stock keybinding templates have an unexpected layout.");
            }

            Root = content.gameObject;
            var staging = OptionsLayout.Rect("StellarWorks keybinding setup", menu.transform, active: false);
            try
            {
                foreach (var group in framework.Input.Actions.GroupBy(action => action.Id.Owner))
                {
                    var header = OptionsLayout.CloneVisual(category, staging);
                    header.name = "Mod keybindings " + group.Key;
                    var label = header.GetComponentInChildren<TMP_Text>(true);
                    label.richText = false;
                    label.text = group.Key == "stellarworks" ? "StellarWorks" :
                        framework.Mods.FirstOrDefault(mod => mod.Id == group.Key)?.DisplayName ?? group.Key;
                    foreach (var action in group)
                    {
                        AddRow(staging, scroll, source, name, action);
                    }
                }
                Refresh();
                // The stock list lays out mod headers and rows alongside its own entries.
                while (staging.childCount > 0)
                {
                    var entry = staging.GetChild(0);
                    _entries.Add(entry.gameObject);
                    entry.SetParent(content, false);
                }
            }
            catch
            {
                Close();
                throw;
            }
            finally
            {
                OptionsLayout.Destroy(staging.gameObject);
            }
        }

        internal GameObject Root { get; }

        private void AddRow(Transform parent, ScrollRect scroll, Button source, TMP_Text sample, ModInputAction action)
        {
            var row = OptionsLayout.CloneVisual((RectTransform)source.transform.parent, parent);
            row.name = action.Id.ToString();
            var name = row.Find(sample.name).GetComponent<TMP_Text>();
            name.richText = false;
            name.textWrappingMode = TextWrappingModes.NoWrap;
            name.overflowMode = TextOverflowModes.Ellipsis;

            var status = OptionsLayout.Text(parent, sample, "", 32);
            status.name = "Binding error";
            status.margin = new Vector4(name.margin.x, 0, 0, 0);
            status.color = new Color(1, .65f, .48f);
            status.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 48);
            status.gameObject.SetActive(false);

            var button = row.Find(source.name).GetComponent<Button>();
            button.name = "Rebind";
            var caption = button.GetComponentInChildren<TMP_Text>(true);
            caption.richText = false;
            caption.textWrappingMode = TextWrappingModes.NoWrap;
            caption.overflowMode = TextOverflowModes.Ellipsis;
            OptionsLayout.Reveal(button, scroll);
            button.onClick.AddListener(() =>
            {
                if (!button.isActiveAndEnabled)
                {
                    return;
                }
                _capture.Start(button, action, Finish);
                Refresh();
            });
            _rows.Add(new BindingRow(action, name, button, caption, status));

            void Finish(string? error)
            {
                if (!button.isActiveAndEnabled)
                {
                    return;
                }
                status.text = error ?? "";
                status.gameObject.SetActive(error != null);
                Refresh();
            }
        }

        internal void Refresh()
        {
            if (Root == null)
            {
                return;
            }
            var translate = _locale != _framework.Localization.Revision;
            _locale = _framework.Localization.Revision;
            foreach (var row in _rows)
            {
                if (translate)
                {
                    row.Label.text = _framework.Localization.Resolve(row.Action.Definition.DisplayName);
                }
                row.Caption.text = _capture.Owns(row.Button) ? "..." : DisplayBinding(row.Action.Binding);
            }
        }

        internal void RefreshAfterReset()
        {
            foreach (var row in _rows)
            {
                row.Status.gameObject.SetActive(false);
            }
            Refresh();
        }

        private static string DisplayBinding(KeyChord binding)
        {
            if (binding.Key is not { } keyName)
            {
                return "Unbound";
            }
            var text = binding.ToString();
            if (Keyboard.current is { } keyboard && Enum.TryParse<Key>(keyName, ignoreCase: true, out var key))
            {
                var control = keyboard[key];
                var displayName = control.shortDisplayName ?? control.displayName;
                if (!string.IsNullOrEmpty(displayName))
                {
                    return text.Substring(0, text.Length - keyName.Length) + displayName;
                }
            }
            return text;
        }

        internal void Close()
        {
            _capture.Cancel();
            foreach (var entry in _entries)
            {
                OptionsLayout.Destroy(entry);
            }
            _entries.Clear();
            _rows.Clear();
        }

        private sealed record BindingRow(ModInputAction Action, TMP_Text Label, Button Button, TMP_Text Caption, TMP_Text Status);
    }
}
