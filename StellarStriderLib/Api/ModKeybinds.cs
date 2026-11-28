using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using StellarStriderLib.Core;
using StellarStriderLib.Runtime;
using UnityEngine.InputSystem;

namespace StellarStriderLib
{
    /// <summary>Owns the keybinds displayed together under one mod's heading.</summary>
    public sealed class ModKeybinds
    {
        private readonly KeybindOverrides _overrides;
        private readonly List<ModKeybind> _bindings = new();

        public string ModId { get; }
        public string Label { get; }
        internal IReadOnlyList<ModKeybind> Bindings => _bindings;

        internal ModKeybinds(string modId, string label, string path)
        {
            ModId = modId;
            Label = label;
            _overrides = new KeybindOverrides(modId, path, message => MelonLogger.Warning(message));
        }

        /// <summary>Registers one button binding. Keep its ID stable across releases.</summary>
        /// <param name="id">A unique ID within this mod.</param>
        /// <param name="label">The text shown in Options.</param>
        /// <param name="defaultPath">A Unity Input System path such as &lt;Keyboard&gt;/f8.</param>
        public ModKeybind Register(string id, string label, string defaultPath)
        {
            Plugin.CheckThread();
            Keys.Identifier(id);
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException("A keybind requires a label.", nameof(label));
            if (_bindings.Any(binding => binding.Id == id))
                throw new ArgumentException($"Keybind already registered: {ModId}:{id}", nameof(id));
            if (!ModKeybind.Accepts(defaultPath))
                throw new ArgumentException("Use a keyboard, mouse or gamepad button path. Escape cancels rebinding.",
                    nameof(defaultPath));

            var binding = new ModKeybind(this, id, label, defaultPath, _overrides.Read(id, ModKeybind.Accepts));
            _bindings.Add(binding);
            return binding;
        }

        internal void Rebind(ModKeybind binding, string path)
        {
            _overrides.Write(binding.Id, path);
            binding.ApplyOverride(path);
        }

        internal void Reset()
        {
            _overrides.Reset(_bindings.Select(binding => binding.Id));
            foreach (var binding in _bindings) binding.ApplyOverride(null);
        }
    }

    /// <summary>A local button binding that follows changes made in Options.</summary>
    public sealed class ModKeybind
    {
        private static readonly char[] PathPatterns = { '*', '{', '}', '#', '\\' };
        internal const string CancelPath = "<Keyboard>/escape";

        private readonly InputAction _action;
        private bool _disposed;

        public string Id { get; }
        public string Label { get; }
        internal ModKeybinds Owner { get; }

        /// <summary>The effective Unity Input System path.</summary>
        public string BindingPath { get; private set; }

        internal ModKeybind(ModKeybinds owner, string id, string label, string defaultPath, string savedPath)
        {
            Owner = owner;
            Id = id;
            Label = label;
            _action = new InputAction(id, InputActionType.Button, defaultPath);
            ApplyOverride(savedPath);
        }

        private bool CanPoll => !_disposed && !ModKeybindPanel.InputBlocked;

        /// <summary>Reports whether the local button is held. Call on Unity's main thread.</summary>
        public bool IsPressed() => CanPoll && _action.IsPressed();

        /// <summary>Reports a new press this frame. Call on Unity's main thread.</summary>
        public bool WasPressedThisFrame() => CanPoll && _action.WasPressedThisFrame();

        /// <summary>Reports a release this frame. Call on Unity's main thread.</summary>
        public bool WasReleasedThisFrame() => CanPoll && _action.WasReleasedThisFrame();

        internal string DisplayString => _action.GetBindingDisplayString(0);

        internal void EnableAction() => _action.Enable();

        internal static bool Accepts(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path[0] != '<' || path != path.Trim() ||
                path.IndexOfAny(PathPatterns) >= 0) return false;

            var end = path.IndexOf('>');
            if (end < 2 || end + 2 >= path.Length || path[end + 1] != '/' ||
                path.IndexOf('<', 1) >= 0 || path.IndexOf('>', end + 1) >= 0) return false;

            var device = InputControlPath.TryGetDeviceLayout(path);
            if (device == null || !(IsLayout(device, "Keyboard") || IsLayout(device, "Mouse") ||
                                    IsLayout(device, "Gamepad"))) return false;

            if (IsLayout(device, "Keyboard") &&
                path.Substring(end + 2).Equals("escape", StringComparison.OrdinalIgnoreCase)) return false;

            var control = InputControlPath.TryGetControlLayout(path);
            return control != null && IsLayout(control, "Button") && !IsLayout(control, "AnyKey");
        }

        private static bool IsLayout(string layout, string parent) =>
            InputSystem.IsFirstLayoutBasedOnSecond(layout, parent);

        internal void ApplyOverride(string path)
        {
            if (_action.bindings[0].overridePath != path)
            {
                var enabled = _action.enabled;
                if (enabled) _action.Disable();
                try
                {
                    if (path == null) _action.RemoveBindingOverride(0);
                    else _action.ApplyBindingOverride(0, path);
                }
                finally
                {
                    if (enabled) _action.Enable();
                }
            }
            BindingPath = _action.bindings[0].effectivePath;
        }

        internal void DisposeAction()
        {
            _disposed = true;
            _action.Dispose();
        }
    }
}
