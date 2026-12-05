using StellarWorks.Configuration;
using StellarWorks.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed record OptionsStyle(Button Button, TMP_Text Label, TMP_InputField Input, Toggle Toggle, TMP_Dropdown Dropdown)
    {
        internal static OptionsStyle From(Button button, GameObject video, GameObject gameplay)
        {
            var label = button.GetComponentInChildren<TMP_Text>(true);
            var input = video.GetComponentInChildren<TMP_InputField>(true);
            var toggle = gameplay.GetComponentsInChildren<Toggle>(true)
                .FirstOrDefault(control => control.GetComponentInParent<TMP_Dropdown>(true) == null);
            var dropdown = gameplay.GetComponentInChildren<TMP_Dropdown>(true);
            if (label == null || input == null || toggle == null || dropdown == null)
            {
                throw new InvalidDataException("The stock Options controls could not be resolved.");
            }
            return new OptionsStyle(button, label, input, toggle, dropdown);
        }
    }

    internal sealed class NativeSettingsPanel
    {
        private readonly Framework _framework;
        private readonly List<SettingRow> _rows = new();
        private readonly List<(SettingsSection Section, Button Reset)> _resets = new();
        private int _locale = -1;
        private bool _closed;

        internal NativeSettingsPanel(Framework framework, GameObject menu, SettingsPage page, OptionsStyle style)
        {
            _framework = framework;
            var frame = OptionsLayout.Rect("StellarWorks settings " + page.Owner, menu.transform, active: false);
            Root = frame.gameObject;
            try
            {
                OptionsLayout.Stretch((RectTransform)menu.transform);
                var content = OptionsLayout.Scroll(frame, out var scroll);
                OptionsLayout.Column(content, 22, new RectOffset(52, 52, 34, 28));
                OptionsLayout.Text(content, style.Label, page.Owner, 62, bold: true);
                foreach (var section in page.Sections)
                {
                    OptionsLayout.Text(content, style.Label, section.Category + " · " + ScopeName(section.Scope), 44, bold: true);
                    foreach (var setting in section.Settings)
                    {
                        AddSetting(content, scroll, setting, style);
                    }
                    if (section.Settings.Any(setting => !setting.IsReadOnly))
                    {
                        AddReset(content, scroll, section, style);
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

        private static string ScopeName(SettingScope scope) => scope switch
        {
            SettingScope.ClientLocal => "Local",
            SettingScope.Startup => "Restart",
            SettingScope.Server => "Server",
            _ => "World"
        };

        private bool Active => !_closed && Root != null && Root.activeInHierarchy;

        private void AddSetting(Transform parent, ScrollRect scroll, Setting setting, OptionsStyle style)
        {
            var row = OptionsLayout.Rect(setting.Id.Name, parent);
            OptionsLayout.Column(row, 4);
            var line = OptionsLayout.Row("Setting", row);
            var label = OptionsLayout.Text(line, style.Label, "", 42);
            var labelSize = OptionsLayout.Size(label, width: 580, height: 66);
            labelSize.minWidth = 140;
            labelSize.flexibleWidth = 0;
            var status = OptionsLayout.Text(row, style.Label, "", 32);
            status.color = new Color(1, .65f, .48f);
            status.gameObject.SetActive(false);
            TMP_Text? description = null;
            if (setting.Description.Key.HasValue || !string.IsNullOrEmpty(setting.Description.Fallback))
            {
                description = OptionsLayout.Text(row, style.Label, "", 32);
            }
            OptionsLayout.Text(row, style.Label, "Default " + SettingsPage.Format(setting.DefaultObject) +
                (setting.RequiresRestart ? " · Restart required" : ""), 29);

            Selectable? control = null;
            Action<object> show;
            if (setting.IsReadOnly)
            {
                var value = OptionsLayout.Text(line, style.Label, "", 29);
                show = next => value.text = SettingsPage.Format(next) + " · Read-only";
            }
            else if (setting.ValueType == typeof(bool))
            {
                var toggle = OptionsLayout.CloneVisual(style.Toggle, line);
                toggle.group = null;
                control = toggle;
                show = value => toggle.SetIsOnWithoutNotify((bool)value);
                toggle.onValueChanged.AddListener(value => Edit(() => value));
            }
            else if (setting.ValueType.IsEnum)
            {
                var choices = Enum.GetValues(setting.ValueType).Cast<object>().Distinct().ToArray();
                var dropdown = OptionsLayout.CloneVisual(style.Dropdown, line);
                dropdown.ClearOptions();
                dropdown.AddOptions(choices.Select(SettingsPage.Format).ToList());
                dropdown.captionText.richText = dropdown.itemText.richText = false;
                control = dropdown;
                show = value => dropdown.SetValueWithoutNotify(Array.IndexOf(choices, value));
                dropdown.onValueChanged.AddListener(index => Edit(() => choices[index]));
            }
            else
            {
                var field = OptionsLayout.CloneVisual(style.Input, line);
                field.contentType = TMP_InputField.ContentType.Standard;
                field.lineType = TMP_InputField.LineType.SingleLine;
                field.characterLimit = setting.ValueType == typeof(string) ? setting.MaximumLength : 64;
                field.inputValidator = null;
                control = field;
                show = value => field.SetTextWithoutNotify(SettingsPage.Format(value));
                field.onEndEdit.AddListener(text =>
                {
                    if (field.wasCanceled)
                    {
                        Restore();
                    }
                    else
                    {
                        Edit(() => SettingsPage.ParseText(setting, text));
                    }
                });
            }

            Button? reset = null;
            if (control != null)
            {
                var size = OptionsLayout.Size(control, control is Toggle ? 66 : 408, 66);
                size.minWidth = control is Toggle ? 62 : 170;
                OptionsLayout.Reveal(control, scroll);
                control.gameObject.SetActive(true);
                reset = OptionsLayout.Button(style.Button, line, scroll, "Reset", () => Edit(() => setting.DefaultObject), 116);
            }
            _rows.Add(new SettingRow(setting, label, description, control, reset, show));

            void Edit(Func<object> read)
            {
                if (!Active || !setting.CanEdit)
                {
                    return;
                }
                try
                {
                    SettingsPage.Save(setting, read());
                    status.gameObject.SetActive(false);
                }
                catch (Exception error)
                {
                    status.text = error.Message;
                    status.gameObject.SetActive(true);
                }
                Restore();
            }

            void Restore()
            {
                if (Active && setting.IsAvailable)
                {
                    show(setting.Read(pending: true));
                }
            }
        }

        private void AddReset(Transform parent, ScrollRect scroll, SettingsSection section, OptionsStyle style)
        {
            var line = OptionsLayout.Row("Category reset", parent);
            var prompt = OptionsLayout.Row("Restore defaults", parent);
            var status = OptionsLayout.Text(prompt, style.Label, "Restore this section's defaults?", 24);
            var reset = OptionsLayout.Button(style.Button, line, scroll, "Reset category", () =>
            {
                status.text = "Restore this section's defaults?";
                prompt.gameObject.SetActive(true);
            }, 240);
            OptionsLayout.Button(style.Button, prompt, scroll, "Confirm", () =>
            {
                if (!Active)
                {
                    return;
                }
                try
                {
                    section.Reset();
                    prompt.gameObject.SetActive(false);
                    Refresh();
                }
                catch (Exception error)
                {
                    status.text = error.Message;
                }
            });
            OptionsLayout.Button(style.Button, prompt, scroll, "Cancel", () => prompt.gameObject.SetActive(false));
            prompt.gameObject.SetActive(false);
            _resets.Add((section, reset));
        }

        internal void Refresh()
        {
            if (_closed || Root == null)
            {
                return;
            }
            var translate = _locale != _framework.Localization.Revision;
            _locale = _framework.Localization.Revision;
            foreach (var row in _rows)
            {
                var available = row.Setting.IsAvailable;
                var editable = available && row.Setting.CanEdit;
                if (translate)
                {
                    row.Label.text = _framework.Localization.Resolve(row.Setting.DisplayName);
                    if (row.Description != null)
                    {
                        row.Description.text = _framework.Localization.Resolve(row.Setting.Description);
                    }
                }
                if (row.Control != null)
                {
                    row.Control.interactable = editable;
                    row.Reset!.interactable = editable;
                }
                if (available && row.Control is not TMP_InputField { isFocused: true })
                {
                    row.Show(row.Setting.Read(pending: true));
                }
            }
            foreach (var (section, reset) in _resets)
            {
                reset.interactable = section.Settings.Any(setting => setting.CanEdit);
            }
        }

        internal void Close()
        {
            _closed = true;
            OptionsLayout.Destroy(Root);
        }

        private sealed record SettingRow(Setting Setting, TMP_Text Label, TMP_Text? Description, Selectable? Control,
            Button? Reset, Action<object> Show);
    }
}
