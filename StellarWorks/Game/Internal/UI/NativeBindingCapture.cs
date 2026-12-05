using StellarWorks.Input;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using RebindingOperation = UnityEngine.InputSystem.InputActionRebindingExtensions.RebindingOperation;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeBindingCapture
    {
        private static readonly string[] Modifiers =
            { "leftCtrl", "rightCtrl", "leftAlt", "rightAlt", "leftShift", "rightShift", "leftMeta", "rightMeta" };
        private RebindingOperation? _operation;
        private Button? _target;
        private Action<string?>? _finished;
        private ModInputAction? _action;
        private KeyModifiers _modifiers;
        private bool _meta;
        private int _endedFrame = -1;

        internal bool BlocksInput => _operation != null || _endedFrame == Time.frameCount;
        internal bool Owns(Button button) => _operation != null && _target == button;

        internal void Start(Button target, ModInputAction action, Action<string?> finished)
        {
            if (Owns(target))
            {
                return;
            }
            Cancel();
            if (Keyboard.current == null)
            {
                finished("No keyboard is available.");
                return;
            }

            target.Select();
            (_target, _action, _finished) = (target, action, finished);
            try
            {
                _operation = new RebindingOperation()
                    .WithExpectedControlType<KeyControl>()
                    .WithControlsHavingToMatchPath("<Keyboard>")
                    .WithCancelingThrough("<Keyboard>/escape")
                    .WithMatchingEventsBeingSuppressed()
                    .WithTimeout(10)
                    .OnApplyBinding((_, _) => { })
                    .OnComplete(operation => Finish(operation.selectedControl as KeyControl))
                    .OnCancel(_ => Finish(null));
                foreach (var modifier in Modifiers)
                {
                    _operation.WithControlsExcluding("<Keyboard>/" + modifier);
                }
                InputSystem.onEvent += ReadModifiers;
                _operation.Start();
            }
            catch (Exception error)
            {
                Finish(null, error.Message);
            }
        }

        private void ReadModifiers(InputEventPtr input, InputDevice device)
        {
            if (device is not Keyboard keyboard || (!input.IsA<StateEvent>() && !input.IsA<DeltaStateEvent>()))
            {
                return;
            }
            _modifiers = KeyModifiers.None;
            if (Pressed(keyboard.leftCtrlKey, input) || Pressed(keyboard.rightCtrlKey, input))
            {
                _modifiers |= KeyModifiers.Ctrl;
            }
            if (Pressed(keyboard.leftAltKey, input) || Pressed(keyboard.rightAltKey, input))
            {
                _modifiers |= KeyModifiers.Alt;
            }
            if (Pressed(keyboard.leftShiftKey, input) || Pressed(keyboard.rightShiftKey, input))
            {
                _modifiers |= KeyModifiers.Shift;
            }
            _meta = Pressed(keyboard.leftMetaKey, input) || Pressed(keyboard.rightMetaKey, input);
        }

        private static bool Pressed(KeyControl key, InputEventPtr input) =>
            key.ReadValueFromEvent(input, out var value) ? value >= key.pressPointOrDefault : key.isPressed;

        internal void CheckFocus()
        {
            if (_operation != null && (_target == null || !_target.isActiveAndEnabled ||
                EventSystem.current?.currentSelectedGameObject != _target.gameObject))
            {
                Cancel();
            }
        }

        internal void Cancel()
        {
            if (_operation != null)
            {
                Finish(null);
            }
        }

        private void Finish(KeyControl? key, string? error = null)
        {
            var action = _action;
            var finished = _finished;
            var operation = _operation;
            _operation = null;
            _target = null;
            _action = null;
            _finished = null;
            _endedFrame = Time.frameCount;
            InputSystem.onEvent -= ReadModifiers;
            operation?.Dispose();

            if (key != null)
            {
                try
                {
                    if (_meta)
                    {
                        throw new FormatException("Use Ctrl, Alt or Shift as modifiers.");
                    }
                    var prefix = (_modifiers.HasFlag(KeyModifiers.Ctrl) ? "Ctrl+" : "") +
                                 (_modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "") +
                                 (_modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "");
                    action!.Rebind(KeyChord.Parse(prefix + key.keyCode));
                }
                catch (Exception failure)
                {
                    error = failure.Message;
                }
            }
            finished?.Invoke(error);
        }
    }
}
