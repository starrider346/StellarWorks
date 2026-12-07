using Players.Interface.Model;
using Players.LocalClient.Controls.Input;
using UnityEngine.InputSystem;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class MenuInputCapture
    {
        private readonly List<InputAction> _suspended = new();

        internal bool Suspend(PlayerInput player, Func<bool> menuIsOpen)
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
                    if (!menuIsOpen())
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        internal void Restore(PlayerInput? player, Action<string> log)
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
                    log($"Could not restore input action '{action.name}'. {error}");
                }
            }
            _suspended.Clear();
        }

        internal static void Describe(PatchPlan plan)
        {
            plan.Add(PatchTargets.Method(typeof(PlayerInputSwitcher), nameof(PlayerInputSwitcher.OnPlayerStateChange),
                typeof(void), typeof(PlayerStateChange)), typeof(MenuInputCapture), prefix: nameof(BeforePlayerStateChange),
                finalizer: nameof(AfterPlayerStateChange));
        }

        private static void BeforePlayerStateChange(PlayerInputSwitcher __instance, PlayerStateChange __0, out NativeConsole? __state)
        {
            var game = GameBootstrap.Current;
            var player = __instance.GetComponent<PlayerInput>();
            game?.Crafting?.PlayerStateChanging(player);
            var console = game?.Console;
            __state = console?.PrepareForStateChange(player, __0) == true ? console : null;
        }

        private static void AfterPlayerStateChange(NativeConsole? __state) => __state?.ResumeAfterStateChange();
    }
}
