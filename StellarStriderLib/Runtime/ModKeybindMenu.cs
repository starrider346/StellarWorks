using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using MelonLoader;
using TMPro;
using UI.Common;
using UI.Options;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using RebindingOperation = UnityEngine.InputSystem.InputActionRebindingExtensions.RebindingOperation;

namespace StellarStriderLib.Runtime
{
    internal static class ModKeybindMenu
    {
        internal static void Install(HarmonyLib.Harmony harmony)
        {
            try
            {
                var open = AccessTools.Method(typeof(MenuNavigation), "InitMenu") ??
                    throw new MissingMethodException(typeof(MenuNavigation).FullName, "InitMenu");
                var reset = AccessTools.Method(typeof(ResetKeybindsButton), nameof(ResetKeybindsButton.ResetKeybinds));
                harmony.Patch(open, postfix: new HarmonyMethod(typeof(ModKeybindMenu), nameof(AddSections)));
                harmony.Patch(reset, postfix: new HarmonyMethod(typeof(ModKeybindMenu), nameof(ResetBindings)));
            }
            catch (Exception error)
            {
                MelonLogger.Warning("Could not install mod Keybinds menu: " + error.Message);
            }
        }

        private static void AddSections(GameObject ____currentMenu)
        {
            var root = ____currentMenu;
            if (root == null || root.name != "OptionsMenuKeybindings" || root.GetComponent<ModKeybindPanel>() != null)
                return;

            var sections = StriderKeybinds.Sections.Where(section => section.Bindings.Count > 0).ToArray();
            if (sections.Length == 0) return;

            ModKeybindPanel panel = null;
            try
            {
                panel = root.AddComponent<ModKeybindPanel>();
                panel.Build(sections);
            }
            catch (Exception error)
            {
                if (panel != null) Object.DestroyImmediate(panel);
                MelonLogger.Warning("Could not add mod Keybinds sections: " + error);
            }
        }

        private static void ResetBindings(ResetKeybindsButton __instance)
        {
            ModKeybindPanel.CancelCapture();
            foreach (var section in StriderKeybinds.Sections)
            {
                try
                {
                    section.Reset();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    MelonLogger.Warning($"Could not reset keybinds for {section.ModId}. {error.Message}");
                }
            }
            __instance.GetComponentInParent<ModKeybindPanel>()?.Refresh();
        }
    }

    internal sealed class ModKeybindPanel : MonoBehaviour
    {
        private static ModKeybindPanel _capturing;
        private static int _captureEndedFrame = -1;
        private readonly List<Row> _rows = new();
        private RebindingOperation _operation;
        private string _selectedPath;

        internal static bool InputBlocked => _capturing != null || Time.frameCount == _captureEndedFrame;

        internal void Build(IEnumerable<ModKeybinds> sections)
        {
            var section = transform.Find("OptionsSection");
            var content = section.Find("OptionsWrapper");
            var scroll = section.GetComponent<ScrollRect>();
            var headerTemplate = content.Find("___Player");
            var rowTemplate = content.Find("Interact");

            var staging = new GameObject("SSLib Keybind Templates");
            staging.SetActive(false);
            try
            {
                foreach (var mod in sections)
                {
                    var header = Clone(headerTemplate, staging.transform, mod.ModId);
                    SetText(header.Find("Text (TMP)").GetComponent<TMP_Text>(), mod.Label);
                    foreach (var binding in mod.Bindings)
                    {
                        var row = Clone(rowTemplate, staging.transform, $"{mod.ModId}:{binding.Id}");
                        Object.DestroyImmediate(row.GetComponent<ControlKeybindInput>());
                        SetText(row.Find("Text (TMP)").GetComponent<TMP_Text>(), binding.Label);

                        var button = row.Find("TextInput").GetComponent<Button>();
                        var display = button.transform.Find("Text").GetComponent<TMP_Text>();
                        var view = new Row(binding, display);
                        view.Refresh();
                        _rows.Add(view);
                        button.onClick = new Button.ButtonClickedEvent();
                        button.onClick.AddListener(() => BeginCapture(view));
                        button.navigation = new Navigation { mode = Navigation.Mode.Automatic };
                        OptionsLayout.RevealWhenSelected(button.gameObject, scroll);
                    }
                }

                while (staging.transform.childCount > 0)
                    staging.transform.GetChild(0).SetParent(content, false);
            }
            finally
            {
                Object.Destroy(staging);
            }
        }

        private static Transform Clone(Transform template, Transform parent, string name)
        {
            var clone = Object.Instantiate(template, parent, false);
            clone.name = name;
            foreach (var localizer in clone.GetComponentsInChildren<LocalizeStringEvent>(true))
                Object.DestroyImmediate(localizer);
            return clone;
        }

        private static void SetText(TMP_Text text, string value)
        {
            text.richText = false;
            text.text = value;
        }

        private void BeginCapture(Row row)
        {
            if (_capturing != null) return;
            _capturing = this;
            SetText(row.Display, "Press a button (Esc to cancel)");
            try
            {
                _operation = new RebindingOperation()
                    .WithExpectedControlType<ButtonControl>()
                    .WithControlsHavingToMatchPath("<Keyboard>")
                    .WithControlsHavingToMatchPath("<Mouse>")
                    .WithControlsHavingToMatchPath("<Gamepad>")
                    .WithMatchingEventsBeingSuppressed()
                    .WithCancelingThrough(ModKeybind.CancelPath)
                    .WithTimeout(10f)
                    .OnApplyBinding((_, path) => _selectedPath = path)
                    .OnComplete(_ => FinishCapture(row, _selectedPath))
                    .OnCancel(_ => FinishCapture(row, null));
                _operation.Start();
            }
            catch (Exception error)
            {
                FinishCapture(row, null);
                MelonLogger.Warning($"Could not start rebinding {row.Binding.Owner.ModId}:{row.Binding.Id}. {error.Message}");
            }
        }

        private void FinishCapture(Row row, string path)
        {
            _operation?.Dispose();
            _operation = null;
            _selectedPath = null;
            _capturing = null;
            _captureEndedFrame = Time.frameCount;

            if (path != null)
            {
                try
                {
                    if (ModKeybind.Accepts(path)) row.Binding.Owner.Rebind(row.Binding, path);
                    else MelonLogger.Warning($"Unsupported keybind control: {path}.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    MelonLogger.Warning($"Could not save keybind {row.Binding.Owner.ModId}:{row.Binding.Id}. {error.Message}");
                }
            }
            row.Refresh();
        }

        internal static void CancelCapture() => _capturing?._operation?.Cancel();

        internal void Refresh()
        {
            foreach (var row in _rows) row.Refresh();
        }

        private void OnEnable() => Refresh();

        private void OnDisable()
        {
            if (_capturing == this) CancelCapture();
        }

        private sealed class Row
        {
            internal readonly ModKeybind Binding;
            internal readonly TMP_Text Display;

            internal Row(ModKeybind binding, TMP_Text display)
            {
                Binding = binding;
                Display = display;
            }

            internal void Refresh()
            {
                if (Display != null) SetText(Display, Binding.DisplayString);
            }
        }
    }
}
