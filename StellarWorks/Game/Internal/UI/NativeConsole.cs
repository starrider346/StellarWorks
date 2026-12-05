using global::Core.Services;
using Players.Interface.Model;
using Players.LocalClient.Controls.Input;
using Saving.Interface.Services;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Input;
using UI.Common;
using UI.Interface.Model;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeConsole : IDisposable
    {
        private const int CommandHistoryLimit = 100;
        private readonly Action<string> _log;
        private readonly ConsoleService _console;
        private readonly ModInputAction _toggle;
        private readonly List<InputAction> _suspended = new();
        private readonly List<string> _history = new(CommandHistoryLimit);
        private ConsoleView? _view;
        private EventSystem? _eventSystem;
        private GameObject? _previousSelection;
        private PlayerInput? _player;
        private MenuTracker? _tracker;
        private IGameSaver? _thumbnailSave;
        private bool _open;
        private bool _failed;
        private float _reveal;
        private int _closedFrame = -1;
        private long _outputRevision = -1;
        private int _historyIndex = -1;
        private string _draft = string.Empty;

        internal NativeConsole(Action<string> log, ConsoleService console, InputService input)
        {
            if (Application.isBatchMode || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                throw new InvalidOperationException("The command console requires graphical presentation.");
            }
            (_log, _console) = (log, console);
            _toggle = input.Register(new ContentId("stellarworks", "toggle_console"),
                new InputActionDefinition("Toggle Command Console", KeyChord.Parse("Backquote"))
                {
                    Contexts = InputContext.Title | InputContext.Gameplay
                });
        }

        internal KeyChord ToggleBinding => _toggle.Binding;

        internal static void DescribeInput(PatchPlan plan)
        {
            plan.Add(PatchTargets.Method(typeof(PlayerInputSwitcher), nameof(PlayerInputSwitcher.OnPlayerStateChange),
                typeof(void), typeof(PlayerStateChange)), typeof(NativeConsole), prefix: nameof(BeforePlayerStateChange),
                finalizer: nameof(AfterPlayerStateChange));
        }

        private static void BeforePlayerStateChange(PlayerInputSwitcher __instance, PlayerStateChange __0, out NativeConsole? __state)
        {
            __state = null;
            var console = GameBootstrap.Current?.Console;
            if (console?._player is not { } player || player == null || __instance.GetComponent<PlayerInput>() != player)
            {
                return;
            }

            var previous = __0.PreviousState.Type;
            var next = __0.NewState.Type;
            if (!NativeConsoleCommands.CanToggleNoclip(previous) || !NativeConsoleCommands.CanToggleNoclip(next) ||
                NativeConsoleCommands.IsNoclip(previous) == NativeConsoleCommands.IsNoclip(next))
            {
                console.Close();
                return;
            }

            console.RestoreInputActions(player);
            __state = console;
        }

        private static void AfterPlayerStateChange(NativeConsole? __state)
        {
            if (__state is not { _open: true, _player: { } player } || player == null)
            {
                return;
            }
            try
            {
                __state.SuspendInputActions(player);
            }
            catch (Exception error)
            {
                __state.Close();
                __state._log($"Could not capture input after changing flight mode. {error}");
            }
        }

        internal bool Update(PlayerInput? player, bool mayOpen, bool mustClose, bool togglePressed)
        {
            if (_failed)
            {
                return false;
            }
            try
            {
                var keyboard = Keyboard.current;
                CloseWhenInputCaptureEnds(player, mustClose, keyboard);

                if (keyboard != null && Application.isFocused)
                {
                    if (_open && togglePressed)
                    {
                        Close();
                    }
                    else if (_open)
                    {
                        ReadInput(keyboard);
                    }
                    else if (mayOpen && _closedFrame != Time.frameCount && togglePressed)
                    {
                        Open(player);
                    }
                }

                if (_view != null && (_open || _reveal > 0))
                {
                    _reveal = Mathf.MoveTowards(_reveal, _open ? 1 : 0, Time.unscaledDeltaTime * 7);
                    _view.Reveal(_reveal);
                    if (_open && _console.ReadChanges(ref _outputRevision) is { } lines)
                    {
                        _view.SetOutput(lines);
                    }
                }
                if (_thumbnailSave is { } saver && !saver.IsCurrentlySaving())
                {
                    _thumbnailSave = null;
                    _view?.RestoreCanvas();
                }
                return _open || _closedFrame == Time.frameCount;
            }
            catch (Exception error)
            {
                _failed = true;
                EndSession();
                _log($"StellarWorks command console stopped. {error}");
                return true;
            }
        }

        private void CloseWhenInputCaptureEnds(PlayerInput? player, bool mustClose, Keyboard? keyboard)
        {
            if (_open && (mustClose || keyboard == null || !Application.isFocused ||
                          _eventSystem == null || _eventSystem != EventSystem.current || !ReferenceEquals(_player, player) ||
                          player != null && !player.isActiveAndEnabled))
            {
                Close();
            }
        }

        private void Open(PlayerInput? player)
        {
            var eventSystem = EventSystem.current;
            var tracker = player != null ? ServiceLocator.GetService<MenuTracker>() : null;
            if (eventSystem == null || player != null && (tracker == null || !player.isActiveAndEnabled))
            {
                return;
            }

            _view ??= new ConsoleView(Close);
            _eventSystem = eventSystem;
            _previousSelection = eventSystem.currentSelectedGameObject;
            _player = player;
            _open = true;

            if (player != null)
            {
                if (SuspendInputActions(player))
                {
                    return;
                }

                _tracker = tracker;
                tracker!.TrackMenu(_view.Menu);
            }
            if (_open)
            {
                _view.Show();
                _view.Focus();
            }
        }

        private bool SuspendInputActions(PlayerInput player)
        {
            var actions = player.actions;
            var escape = actions.FindAction("Common/Escape", throwIfNotFound: true);
            foreach (var map in actions.actionMaps)
            {
                foreach (var action in map.actions)
                {
                    if (action == escape || !action.enabled)
                    {
                        continue;
                    }
                    _suspended.Add(action);
                    action.Disable();
                    if (!_open)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ReadInput(Keyboard keyboard)
        {
            if (_player == null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Close();
                return;
            }

            var view = _view!;
            if (keyboard.tabKey.wasPressedThisFrame)
            {
                view.SetInput(_console.Complete(view.Input.text));
            }
            else if (keyboard.upArrowKey.wasPressedThisFrame || keyboard.downArrowKey.wasPressedThisFrame)
            {
                RecallHistory(view, older: keyboard.upArrowKey.wasPressedThisFrame);
            }
            else if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
            {
                var command = view.Input.text.Trim();
                RememberCommand(command);
                _console.Execute(command);
                if (!_open)
                {
                    return;
                }
                view.SetInput(string.Empty);
            }
            view.Focus();
        }

        private void RememberCommand(string command)
        {
            _historyIndex = -1;
            _draft = string.Empty;
            if (command.Length == 0 || _history.Count > 0 && _history[_history.Count - 1] == command)
            {
                return;
            }
            if (_history.Count == CommandHistoryLimit)
            {
                _history.RemoveAt(0);
            }
            _history.Add(command);
        }

        private void RecallHistory(ConsoleView view, bool older)
        {
            if (older)
            {
                if (_history.Count == 0)
                {
                    return;
                }
                if (_historyIndex < 0)
                {
                    _draft = view.Input.text;
                    _historyIndex = _history.Count;
                }
                _historyIndex = Math.Max(0, _historyIndex - 1);
            }
            else if (_historyIndex < 0)
            {
                return;
            }
            else if (++_historyIndex == _history.Count)
            {
                _historyIndex = -1;
            }
            view.SetInput(_historyIndex < 0 ? _draft : _history[_historyIndex]);
        }

        private void Close()
        {
            if (!_open)
            {
                return;
            }
            _open = false;
            _closedFrame = Time.frameCount;
            var tracker = _tracker;
            var player = _player;
            var eventSystem = _eventSystem;
            var selection = _previousSelection;
            (_tracker, _player, _eventSystem, _previousSelection) = (null, null, null, null);

            try
            {
                if (_view != null)
                {
                    _view.ReleaseFocus(eventSystem, selection);
                }
            }
            catch (Exception error)
            {
                _log($"Could not release StellarWorks console focus. {error}");
            }
            try
            {
                if (tracker != null && _view != null)
                {
                    tracker.UntrackMenu(_view.Menu);
                }
            }
            catch (Exception error)
            {
                _log($"Could not untrack the StellarWorks console menu. {error}");
            }
            RestoreInputActions(player);
        }

        private void RestoreInputActions(PlayerInput? player)
        {
            foreach (var action in _suspended)
            {
                if (player == null || !player.isActiveAndEnabled)
                {
                    break;
                }
                try
                {
                    action.Enable();
                }
                catch (Exception error)
                {
                    _log($"Could not restore input action '{action.name}'. {error}");
                }
            }

            _suspended.Clear();
        }

        internal void RestoreAfterSave(IGameSaver saver) => _thumbnailSave = saver;

        internal void EndSession()
        {
            Close();
            _view?.Dispose();
            _view = null;
            _thumbnailSave = null;
            _reveal = 0;
            _outputRevision = -1;
            _historyIndex = -1;
            _draft = string.Empty;
        }

        public void Dispose() => EndSession();
    }

    internal sealed class ConsoleMenu : MonoBehaviour, IClosableMenu
    {
        internal Action? CloseConsole { get; set; }

        public void Close() => CloseConsole?.Invoke();
    }
}
