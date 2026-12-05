using global::Core.Services;
using Players.Interface.Services;
using Players.LocalClient.Controls.Input;
using Players.Services;
using StellarWorks.Core;
using StellarWorks.Input;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeKeyboard : IDisposable
    {
        private static readonly string[] NativeMaps = { "Common", "Walking", "Piloting", "Interacting" };
        private readonly Framework _framework;
        private readonly Dictionary<string, Key> _keys = new(StringComparer.Ordinal);
        private readonly Func<KeyChord, KeySample> _sample;
        private PlayerInput? _player;
        private int _scene = int.MinValue;
        private double _nextProbe;
        private bool _gameplay;
        private bool _failed;

        internal NativeConsole? Console { private get; set; }

        internal NativeKeyboard(Framework framework)
        {
            _framework = framework;
            _sample = Sample;
            framework.Input.NativeConflict = binding => Conflicts(binding, activeOnly: false);
            framework.Input.NativeConsumes = binding => _gameplay && Conflicts(binding, activeOnly: true);
        }

        internal void Update(bool optionsOpen, bool capturingBinding)
        {
            if (_failed)
            {
                return;
            }
            try
            {
                var scene = SceneManager.GetActiveScene();
                if (_scene != scene.handle)
                {
                    Console?.EndSession();
                    EndSession();
                    _scene = scene.handle;
                }

                var title = scene.buildIndex == 0;
                var local = scene.name == "MainGame" && ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer != null;
                if (!title && !local)
                {
                    Console?.EndSession();
                    _framework.Input.ReleaseAll();
                    return;
                }

                var now = Time.unscaledTimeAsDouble;
                if (local && (_player == null || !_player.isActiveAndEnabled) && now >= _nextProbe)
                {
                    _nextProbe = now + .5;
                    _player = Object.FindFirstObjectByType<PlayerInputSwitcher>()?.GetComponent<PlayerInput>();
                }

                var paused = local && ServiceLocator.GetService<IPlayerPauseStateProxy>()?.IsPaused == true;
                var closableMenu = ServiceLocator.GetService<global::UI.Interface.Services.IClosableMenuService>()?.HasClosableMenuOpen() == true;
                var nativeMenu = optionsOpen || local && (paused || closableMenu);
                var textFocused = TextFocused();
                var console = Console;
                var consoleConsumesInput = console?.Update(local ? _player : null,
                    mayOpen: (title || _player != null) && !nativeMenu && !closableMenu && !textFocused && !capturingBinding,
                    mustClose: optionsOpen || paused || capturingBinding,
                    togglePressed: Sample(console.ToggleBinding).Pressed) == true;
                _gameplay = local && !nativeMenu;
                var context = nativeMenu ? InputContext.Interface : title ? InputContext.Title : InputContext.Gameplay;
                _framework.Input.Poll(context, textFocused, _sample, capturingBinding || consoleConsumesInput);
            }
            catch (Exception error)
            {
                _failed = true;
                Console?.EndSession();
                EndSession();
                _framework.Log($"Local StellarWorks shortcut input stopped. {error}");
            }
        }

        private static bool TextFocused() => EventSystem.current?.currentSelectedGameObject is { } selected && selected != null &&
            (selected.GetComponent<TMP_InputField>() is { isFocused: true } ||
             selected.GetComponent<InputField>() is { isFocused: true });

        private bool Conflicts(KeyChord chord, bool activeOnly)
        {
            if (Control(chord) is not { } control)
            {
                return false;
            }
            if (_player != null && _player.actions is { } actions)
            {
                return Conflicts(actions, control, activeOnly);
            }
            if (activeOnly)
            {
                return false;
            }
            foreach (var asset in UnityEngine.Resources.FindObjectsOfTypeAll<InputActionAsset>())
            {
                if (asset.FindActionMap("Walking") != null && Conflicts(asset, control, activeOnly: false))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool Conflicts(InputActionAsset asset, InputControl key, bool activeOnly)
        {
            foreach (var name in NativeMaps)
            {
                var map = asset.FindActionMap(name);
                if (map == null)
                {
                    continue;
                }
                foreach (var action in map.actions)
                {
                    if (activeOnly && !action.enabled)
                    {
                        continue;
                    }
                    foreach (var binding in action.bindings)
                    {
                        if (!binding.isComposite && !string.IsNullOrEmpty(binding.effectivePath) &&
                        InputControlPath.Matches(binding.effectivePath, key))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private KeySample Sample(KeyChord chord)
        {
            if (Control(chord) is not { } key || key.device is not Keyboard keyboard)
            {
                return default;
            }
            var modifiers = KeyModifiers.None;
            if (keyboard.ctrlKey.isPressed)
            {
                modifiers |= KeyModifiers.Ctrl;
            }
            if (keyboard.altKey.isPressed)
            {
                modifiers |= KeyModifiers.Alt;
            }
            if (keyboard.shiftKey.isPressed)
            {
                modifiers |= KeyModifiers.Shift;
            }
            if (modifiers != chord.Modifiers || keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed)
            {
                return default;
            }
            return new KeySample(key.wasPressedThisFrame, key.isPressed);
        }

        private KeyControl? Control(KeyChord chord)
        {
            if (Keyboard.current is not { } keyboard || chord.Key is not { } name)
            {
                return null;
            }
            if (!_keys.TryGetValue(name, out var key))
            {
                if (!Enum.TryParse(name, ignoreCase: false, out key))
                {
                    _framework.Log($"Unity Input System does not recognize the StellarWorks key '{name}'.");
                    key = Key.None;
                }
                _keys.Add(name, key);
            }
            return key == Key.None ? null : keyboard[key];
        }

        internal void EndSession()
        {
            _gameplay = false;
            _player = null;
            _nextProbe = 0;
            _framework.Input.ReleaseAll();
        }

        public void Dispose()
        {
            _framework.Input.NativeConflict = null;
            _framework.Input.NativeConsumes = null;
            EndSession();
        }
    }
}
