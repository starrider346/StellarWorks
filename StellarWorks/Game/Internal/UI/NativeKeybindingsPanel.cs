using StellarWorks.Core;
using StellarWorks.Input;
using TMPro;
using UI.Options;
using UnityEngine;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeKeybindingsPanel
    {
        private readonly Framework _framework;
        private readonly NativeBindingCapture _capture;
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
            if (source == null || name == null || content.GetComponent<VerticalLayoutGroup>() == null)
            {
                throw new InvalidDataException("The stock Interact keybinding row has an unexpected layout.");
            }

            var panel = OptionsLayout.Rect("StellarWorks mod keybindings", content, active: false);
            Root = panel.gameObject;
            try
            {
                OptionsLayout.Column(panel, 10, new RectOffset(0, 0, 20, 20));
                if (!content.GetComponent<VerticalLayoutGroup>().childControlHeight)
                {
                    panel.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                }
                foreach (var group in framework.Input.Actions.GroupBy(action => action.Id.Owner))
                {
                    OptionsLayout.Text(panel, name, group.Key, name.fontSize, bold: true);
                    foreach (var action in group)
                    {
                        AddRow(panel, scroll, source, name, action);
                    }
                }
                Refresh();
                Root.SetActive(true);
            }
            catch
            {
                Close();
                throw;
            }
        }

        internal GameObject Root { get; }

        private void AddRow(Transform parent, ScrollRect scroll, Button source, TMP_Text sample, ModInputAction action)
        {
            var holder = OptionsLayout.Rect(action.Id.ToString(), parent);
            OptionsLayout.Column(holder, 4);
            var row = OptionsLayout.Row("Binding", holder);
            var name = OptionsLayout.Text(row, sample, "", sample.fontSize);
            var labelSize = OptionsLayout.Size(name, width: 700, height: 68);
            labelSize.minWidth = 230;
            labelSize.flexibleWidth = 0;
            var status = OptionsLayout.Text(holder, sample, "", 24);
            status.color = new Color(1, .65f, .48f);
            status.gameObject.SetActive(false);

            Button? button = null;
            button = OptionsLayout.Button(source, row, scroll, "", () =>
            {
                if (Root == null || !Root.activeInHierarchy)
                {
                    return;
                }
                _capture.Start(button!, action, Finish);
                Refresh();
            }, 390);
            button.name = "Rebind";
            var caption = button.GetComponentInChildren<TMP_Text>(true);
            OptionsLayout.Button(source, row, scroll, "Clear", () => SetBinding(default), 104);
            OptionsLayout.Button(source, row, scroll, "Reset", () => SetBinding(action.Definition.DefaultBinding), 104);
            _rows.Add(new BindingRow(action, name, button, caption));

            void Finish(string? error)
            {
                if (Root == null || !Root.activeInHierarchy)
                {
                    return;
                }
                status.text = error ?? "";
                status.gameObject.SetActive(error != null);
                Refresh();
            }

            void SetBinding(KeyChord binding)
            {
                _capture.Cancel();
                if (Root == null || !Root.activeInHierarchy)
                {
                    return;
                }
                try
                {
                    action.Rebind(binding);
                    Finish(null);
                }
                catch (Exception error)
                {
                    Finish(error.Message);
                }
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
                row.Caption.text = _capture.Owns(row.Button) ? "Press a key (Esc cancels)" :
                    row.Action.Binding.IsBound ? row.Action.Binding.ToString() : "Unbound";
            }
        }

        internal void Close()
        {
            _capture.Cancel();
            OptionsLayout.Destroy(Root);
        }

        private sealed record BindingRow(ModInputAction Action, TMP_Text Label, Button Button, TMP_Text Caption);
    }
}
