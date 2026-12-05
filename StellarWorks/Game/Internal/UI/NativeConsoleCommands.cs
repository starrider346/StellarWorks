using global::Core.Services;
using Managers.Interface;
using Managers.Interface.Services;
using Players;
using Players.Interface.Model;
using Players.Inventory;
using Players.Network;
using Players.Services;
using Saving.Interface.Model;
using Saving.Interface.Services;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Gameplay;
using UnityEngine;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeConsoleCommands
    {
        private static readonly Lazy<Func<TrackedPlayer, PlayerNetworkState>> ReadPlayerState = new(() =>
            (Func<TrackedPlayer, PlayerNetworkState>)PatchTargets.Getter(typeof(TrackedPlayer), "NetworkState",
                typeof(PlayerNetworkState)).CreateDelegate(typeof(Func<TrackedPlayer, PlayerNetworkState>)));
        private static readonly Lazy<Action<PlayerNetworkInputs>> ToggleNativeFlight = new(() =>
            BindNativeToggle("RpcLogic___ToggleCheatFlyState_ServerRPC___"));
        private static readonly Lazy<Action<PlayerNetworkInputs>> ToggleNativeFreeBuild = new(() =>
            BindNativeToggle("RpcLogic___ToggleCheatFreeBuild_ServerRPC___"));

        private readonly GameBootstrap _game;
        private readonly Framework _framework;
        private NativeWorld? _godWorld;
        private PlayerNetworkState? _godPlayer;

        internal NativeConsoleCommands(GameBootstrap game, Framework framework)
        {
            (_game, _framework) = (game, framework);
            Register("dev", "Toggle the game's Use Dev Tools setting.", ToggleDeveloperMode);
            Register("noclip", "Toggle native flight mode. Requires dev and a world you host.", ToggleNoclip);
            Register("creative", "Toggle infinite building. Requires dev and a world you host.", ToggleCreative);
            Register("god", "Toggle collision and oxygen protection for your player in a world you host.", ToggleGod);
            Register("exit", "Close the game without saving.", Exit);
            Register("save", "Save the world you are hosting.", Save);
        }

        private void Register(string name, string description, Action handler) => _framework.Console.Register("stellarworks", name, description, arguments =>
        {
            if (arguments.Length == 0)
            {
                handler();
            }
            else
            {
                Write($"Usage: {name}");
            }
        });

        private void ToggleDeveloperMode()
        {
            var preferences = ServiceLocator.GetService<PreferencesTracker>();
            if (preferences == null)
            {
                Write("Game settings are unavailable.");
                return;
            }
            preferences.UseDevTools = !preferences.UseDevTools;
            Write($"Developer mode {(preferences.UseDevTools ? "enabled" : "disabled")}.");
        }

        private void ToggleNoclip()
        {
            if (!TryGetDevInputs(out var player, out var inputs))
            {
                return;
            }
            var previous = player.ServerState.Type;
            if (!CanToggleNoclip(previous))
            {
                Write("Noclip can only be toggled while walking or flying.");
                return;
            }
            ToggleNativeFlight.Value(inputs);
            var current = player.ServerState.Type;
            Write(current == previous ? "Noclip state did not change." : $"Noclip {(IsNoclip(current) ? "enabled" : "disabled")}.");
        }

        private void ToggleCreative()
        {
            if (!TryGetDevInputs(out var player, out var inputs))
            {
                return;
            }
            ToggleNativeFreeBuild.Value(inputs);
            UnityEngine.Object.FindFirstObjectByType<ToolBelt>()?.ClearSelection();
            Write($"Creative mode {(player.IsUsingCheatFreeBuild ? "enabled" : "disabled")}.");
        }

        private static Action<PlayerNetworkInputs> BindNativeToggle(string name) =>
            (Action<PlayerNetworkInputs>)PatchTargets.Generated(typeof(PlayerNetworkInputs), name, typeof(void))
                .CreateDelegate(typeof(Action<PlayerNetworkInputs>));

        internal static bool IsNoclip(PlayerStateType state) => state is PlayerStateType.CheatFlying or
            PlayerStateType.CheatFlyingHoldingCable or PlayerStateType.CheatFlyingHoldingShipPart;

        internal static bool CanToggleNoclip(PlayerStateType state) => IsNoclip(state) || state is
            PlayerStateType.Walking or PlayerStateType.WalkingHoldingCable or PlayerStateType.WalkingHoldingShipPart;

        private bool TryGetDevInputs(out PlayerNetworkState player, out PlayerNetworkInputs inputs)
        {
            player = null!;
            inputs = null!;
            if (ServiceLocator.GetService<PreferencesTracker>()?.UseDevTools != true)
            {
                Write("Enable developer mode with dev first.");
                return false;
            }
            if (GetLocalAuthorityPlayer() is not { } state)
            {
                return false;
            }
            var nativeInputs = state.GetComponent<PlayerNetworkInputs>();
            if (nativeInputs == null)
            {
                Write("The local player's native controls are unavailable.");
                return false;
            }
            (player, inputs) = (state, nativeInputs);
            return true;
        }

        private PlayerNetworkState? GetLocalAuthorityPlayer()
        {
            if (!CanUseAuthority())
            {
                Write("This command requires a loaded world that you are hosting.");
                return null;
            }
            var player = ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer;
            var state = player != null ? ReadPlayerState.Value(player) : null;
            if (state == null || !state.IsServerInitialized || !state.IsOwner)
            {
                Write("The local player is unavailable.");
                return null;
            }
            return state;
        }

        private void ToggleGod()
        {
            if (!_framework.Modules.Active("native-console-god"))
            {
                Write("God mode is unavailable on this game build.");
                return;
            }
            if (GetLocalAuthorityPlayer() is not { } player)
            {
                return;
            }
            if (Protects(player))
            {
                ResetWorld();
                Write("God mode disabled.");
            }
            else
            {
                (_godWorld, _godPlayer) = (_game.World, player);
                Write("God mode enabled.");
            }
        }

        internal bool Protects(PlayerNetworkState state) => _godWorld != null &&
            ReferenceEquals(_game.World, _godWorld) && ReferenceEquals(_godPlayer, state);

        internal void ResetWorld() => (_godWorld, _godPlayer) = (null, null);

        private bool CanUseAuthority() => !_game.WorldFailurePending && _game.World is { View.CanMutate: true };

        private void Save()
        {
            if (!CanUseAuthority() || _game.World is not { } world)
            {
                Write("Saving requires a loaded world that you are hosting.");
                return;
            }
            var saver = ServiceLocator.GetService<IGameSaver>();
            if (saver == null || string.IsNullOrWhiteSpace(MainGameSceneLoadData.SaveFileFullName))
            {
                Write("The native save slot is unavailable.");
                return;
            }
            if (saver.IsCurrentlySaving())
            {
                Write("A save is already in progress.");
                return;
            }

            string? result = null;
            using var saved = world.Gameplay.Saved.Subscribe(new ContentId("stellarworks", "console_save"),
                success => result = $"Saved '{success.SaveName}'.", new SubscriptionOptions());
            using var failed = world.Gameplay.SaveFailed.Subscribe(new ContentId("stellarworks", "console_save_failed"),
                failure => result = $"Save failed: {failure.Reason}", new SubscriptionOptions());

            try
            {
                saver.SaveGame(new SaveGameParams { IsAutomatic = false });
            }
            finally
            {
                _game.Console?.RestoreAfterSave(saver);
            }
            Write(result ?? "The game did not complete a save. See the game log.");
        }

        private static void Exit()
        {
            ServiceLocator.GetService<INetworkConnectionStopService>()?.StopConnection();
            Application.Quit();
        }

        private void Write(string message) => _framework.Console.WriteLine(message);
    }
}
