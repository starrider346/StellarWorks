using global::Core.Services;
using Players;
using Players.Interface.Services;
using Players.LocalClient.Controls.Input;
using Players.Services;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using UI.Common;
using UI.Interface.Model;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeCraftingBench : IDisposable
    {
        private const double ResponseTimeout = 8;
        private readonly GameBootstrap _game;
        private Session? _session;

        internal NativeCraftingBench(GameBootstrap game) => _game = game;

        internal void PlayerStateChanging(PlayerInput player)
        {
            if (_session is { } session && player == session.Input)
            {
                Close();
            }
        }

        internal bool TryOpen(NativeWorld world, IPart bench, IPlayer player, TrackedPlayerLocalClient local)
        {
            if (_session != null || _game.WorldFailurePending || !Application.isFocused || player.Inventory is not { IsValid: true } inventory ||
                bench.PersistentId is not { } benchId || bench.Custom?.NativeAddress is not { } location)
            {
                return false;
            }
            try
            {
                var tracker = ServiceLocator.GetService<MenuTracker>();
                var eventSystem = EventSystem.current;
                if (tracker == null || eventSystem == null || tracker.HasClosableMenuOpen() || IsPaused() ||
                    !world.CanUseCraftingBench(bench, local))
                {
                    return false;
                }
                var input = Object.FindFirstObjectByType<PlayerInputSwitcher>()?.GetComponent<PlayerInput>();
                if (input == null || !input.isActiveAndEnabled || input.actions?.FindAction("Common/Escape") == null)
                {
                    return false;
                }
                var view = new CraftingBenchView(_game.Definitions, inventory, Close, Craft);
                var session = new Session(world, bench, benchId, new PartAddress(location.ShipId, location.PartId), local, inventory,
                    view, input, tracker, eventSystem);
                _session = session;

                if (!session.InputCapture.Suspend(input, () => _session == session))
                {
                    return false;
                }

                tracker.TrackMenu(view.Menu);
                if (_session != session)
                {
                    return false;
                }
                view.RefreshInventory(inventory.GetSlots());
                view.Show();
                eventSystem.SetSelectedGameObject(null);
                return true;
            }
            catch (Exception error)
            {
                Close();
                _game.Report($"Could not open the crafting bench. {error}");
                return false;
            }
        }

        internal void Update()
        {
            if (_session is not { } session)
            {
                return;
            }
            try
            {
                if (_game.World != session.World || _game.WorldFailurePending || !Application.isFocused || IsPaused() ||
                    session.Input == null || !session.Input.isActiveAndEnabled || EventSystem.current != session.EventSystem ||
                    !session.Inventory.IsValid || !ReferenceEquals(ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer, session.Local) ||
                    !session.World.CanUseCraftingBench(session.Bench, session.Local))
                {
                    Close();
                    return;
                }
                var now = Time.unscaledTimeAsDouble;
                if (session.Pending != 0 && now >= session.Deadline)
                {
                    (session.Pending, session.Recipe) = (0, null);
                    session.View.SetFeedback("Crafting confirmation timed out.");
                }
                if (now >= session.NextRefresh)
                {
                    session.NextRefresh = now + .1;
                    session.View.ApplyFilters();
                    session.View.RefreshInventory(session.Inventory.GetSlots());
                }
            }
            catch (Exception error)
            {
                Close();
                _game.Report($"Could not update the crafting bench. {error}");
            }
        }

        private bool IsPaused() => _game.Options?.IsOpen == true ||
            ServiceLocator.GetService<IPlayerPauseStateProxy>()?.IsPaused == true;

        private void Craft(RecipeDefinition recipe)
        {
            if (_session is not { Pending: 0 } session)
            {
                return;
            }
            try
            {
                if (!session.World.CanUseCraftingBench(session.Bench, session.Local))
                {
                    Close();
                    return;
                }
                var slots = session.Inventory.GetSlots();
                session.View.RefreshInventory(slots);
                var failure = _game.Definitions.IsRecipeUnlocked(recipe.Id)
                    ? NativeInventory.CheckCraft(session.Inventory, recipe, slots)
                    : InventoryFailure.Unavailable;
                if (failure != InventoryFailure.None)
                {
                    session.View.ShowResult(recipe, failure);
                    return;
                }
                if (session.World.Authority)
                {
                    var result = session.World.TryCraft(session.Local.ConnectionId, session.Address, session.BenchId, recipe.Id);
                    session.View.RefreshInventory(session.Inventory.GetSlots());
                    session.View.ShowResult(recipe, result);
                }
                else if (_game.Network?.TrySendCraft(session.Address, session.BenchId, recipe.Id, out var sequence) == true)
                {
                    session.Pending = sequence;
                    session.Deadline = Time.unscaledTimeAsDouble + ResponseTimeout;
                    session.Recipe = recipe;
                    session.View.SetFeedback(null, pending: true);
                }
                else
                {
                    session.View.ShowResult(recipe, InventoryFailure.Unavailable);
                }
            }
            catch (Exception error)
            {
                Close();
                _game.Report($"Could not craft '{recipe.Id}'. {error}");
            }
        }

        internal void Complete(ulong sequence, InventoryFailure result)
        {
            if (_session is not { Recipe: { } recipe } session || session.Pending != sequence)
            {
                return;
            }
            (session.Pending, session.Recipe) = (0, null);
            try
            {
                session.View.ShowResult(recipe, result);
            }
            catch (Exception error)
            {
                Close();
                _game.Report($"Could not show the crafting result for '{recipe.Id}'. {error}");
            }
        }

        internal void Close()
        {
            if (_session is not { } session)
            {
                return;
            }
            _session = null;
            Release(session.View.Dispose);
            if (session.Tracker != null)
            {
                Release(() => session.Tracker.UntrackMenu(session.View.Menu));
            }
            session.InputCapture.Restore(session.Input, _game.Report);
            if (session.EventSystem != null && session.EventSystem == EventSystem.current)
            {
                Release(() => session.EventSystem.SetSelectedGameObject(session.PreviousSelection));
            }
        }

        private void Release(Action release)
        {
            try
            {
                release();
            }
            catch (Exception error)
            {
                _game.Report($"Could not release crafting bench controls. {error}");
            }
        }

        public void Dispose() => Close();

        private sealed class Session(NativeWorld world, IPart bench, Guid benchId, PartAddress address,
            TrackedPlayerLocalClient local, IInventory inventory, CraftingBenchView view, PlayerInput input, MenuTracker tracker,
            EventSystem eventSystem)
        {
            internal readonly NativeWorld World = world;
            internal readonly IPart Bench = bench;
            internal readonly Guid BenchId = benchId;
            internal readonly PartAddress Address = address;
            internal readonly TrackedPlayerLocalClient Local = local;
            internal readonly IInventory Inventory = inventory;
            internal readonly CraftingBenchView View = view;
            internal readonly PlayerInput Input = input;
            internal readonly MenuTracker Tracker = tracker;
            internal readonly EventSystem EventSystem = eventSystem;
            internal readonly GameObject? PreviousSelection = eventSystem.currentSelectedGameObject;
            internal readonly MenuInputCapture InputCapture = new();
            internal ulong Pending;
            internal RecipeDefinition? Recipe;
            internal double Deadline, NextRefresh;
        }
    }

    internal sealed class CraftingBenchMenu : MonoBehaviour, IClosableMenu
    {
        internal Action? CloseBench { get; set; }
        public void Close() => CloseBench?.Invoke();
    }
}
