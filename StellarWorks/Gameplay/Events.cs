using System.Numerics;
using StellarWorks.API;
using StellarWorks.Resources;

namespace StellarWorks.Gameplay
{
    /// <summary>Determines how long an event subscription remains registered.</summary>
    public enum RegistrationLifetime
    {
        /// <summary>Keeps the subscription until disposal or framework shutdown.</summary>
        Framework,

        /// <summary>Keeps the subscription until disposal or the current world session closes.</summary>
        World
    }

    /// <summary>Specifies callback ordering and lifetime for an event subscription.</summary>
    /// <param name="Priority">Callbacks with higher values run first. Ties are ordered by namespaced subscription ID.</param>
    /// <param name="Lifetime">The scope that automatically disposes the subscription.</param>
    public readonly record struct SubscriptionOptions(int Priority = 0, RegistrationLifetime Lifetime = RegistrationLifetime.Framework);

    /// <summary>Carries a world through one of its lifecycle events.</summary>
    /// <param name="World">The world whose lifecycle state changed.</param>
    public sealed record WorldEvent(IWorld World);
    /// <summary>Describes a world session that could not be opened.</summary>
    /// <param name="World">The world view, if it was opened before the failure.</param>
    /// <param name="Role">The local peer's intended role in the session.</param>
    /// <param name="Reason">The reported load failure.</param>
    public sealed record WorldLoadFailedEvent(IWorld? World, SessionRole Role, string Reason);
    /// <summary>Identifies a world save that is about to begin.</summary>
    /// <param name="World">The authoritative world being saved.</param>
    /// <param name="SaveName">The name of the native save.</param>
    public sealed record WorldSavingEvent(IWorld World, string SaveName);
    /// <summary>Reports a completed world save and its matching persistence generation.</summary>
    /// <param name="World">The authoritative world that was saved.</param>
    /// <param name="SaveName">The name of the native save.</param>
    /// <param name="Generation">The generation ID that pairs the native save with its mod data.</param>
    public sealed record WorldSavedEvent(IWorld World, string SaveName, Guid Generation);
    /// <summary>Reports a failed world save.</summary>
    /// <param name="World">The authoritative world that attempted to save.</param>
    /// <param name="SaveName">The name of the attempted native save.</param>
    /// <param name="Reason">The reported save failure.</param>
    public sealed record WorldSaveFailedEvent(IWorld World, string SaveName, string Reason);
    /// <summary>Reports that a ship is tracked by the world session.</summary>
    /// <param name="World">The world tracking the ship.</param>
    /// <param name="Ship">The newly tracked ship.</param>
    /// <param name="IsRestoration">Whether the ship was restored during world loading.</param>
    public sealed record ShipTrackedEvent(IWorld World, IShip Ship, bool IsRestoration);
    /// <summary>Reports that a ship has left the world's tracked entities.</summary>
    /// <param name="World">The world that tracked the ship.</param>
    /// <param name="Ship">The ship view, which has already been invalidated.</param>
    public sealed record ShipUntrackedEvent(IWorld World, IShip Ship);
    /// <summary>Carries the player associated with a tracking or untracking event.</summary>
    /// <param name="World">The world reporting the event.</param>
    /// <param name="Player">The player who entered or left tracking.</param>
    public sealed record PlayerEvent(IWorld World, IPlayer Player);
    /// <summary>Reports a newly unlocked technology on the authority.</summary>
    /// <param name="World">The authoritative world where the unlock occurred.</param>
    /// <param name="ResearchId">The native or registered ID of the technology.</param>
    public sealed record ResearchUnlockedEvent(IWorld World, ContentId ResearchId);
    /// <summary>Carries the part associated with a part lifecycle or observation event.</summary>
    /// <param name="World">The world reporting the event.</param>
    /// <param name="Part">The part involved in the event.</param>
    public sealed record PartEvent(IWorld World, IPart Part);
    /// <summary>Reports a local interaction with a tracked part.</summary>
    /// <param name="World">The world containing the part.</param>
    /// <param name="Part">The part the player interacted with.</param>
    /// <param name="Player">The interacting player, if tracked.</param>
    public sealed record PartInteractedEvent(IWorld World, IPart Part, IPlayer? Player);
    /// <summary>Reports a part that has been placed on the authority.</summary>
    /// <param name="World">The authoritative world where the part was placed.</param>
    /// <param name="Part">The newly placed part.</param>
    /// <param name="Builder">The player who placed it, if tracked.</param>
    public sealed record PartPlacedEvent(IWorld World, IPart Part, IPlayer? Builder);
    /// <summary>Describes why a placement request was rejected.</summary>
    /// <param name="Policy">The subscription ID of the canceling policy, or <see langword="null"/> for a native rejection.</param>
    /// <param name="Reason">The explanation reported for the rejection.</param>
    public sealed record PlacementRejection(ContentId? Policy, string Reason);
    /// <summary>Reports a rejected part placement.</summary>
    /// <param name="Request">The original placement request.</param>
    /// <param name="Rejection">The policy or native reason for rejecting the request.</param>
    public sealed record PlacementRejectedEvent(PlacementRequest Request, PlacementRejection Rejection);

    /// <summary>Exposes a proposed part placement to authority-side policies.</summary>
    public sealed class PlacementRequest
    {
        private ContentId? _subscriber;

        internal PlacementRequest(IWorld world, IShip ship, IPlayer? player, ContentId definitionId, Vector3 localPosition)
        {
            World = world;
            Ship = ship;
            Player = player;
            DefinitionId = definitionId;
            LocalPosition = localPosition;
        }

        /// <summary>Gets the world that received the request.</summary>
        public IWorld World { get; }
        /// <summary>Gets the ship the part would be placed on.</summary>
        public IShip Ship { get; }
        /// <summary>Gets the requesting player, if tracked.</summary>
        public IPlayer? Player { get; }
        /// <summary>Gets the definition ID the player requested to place.</summary>
        public ContentId DefinitionId { get; }
        /// <summary>Gets the proposed position in ship-local coordinates.</summary>
        public Vector3 LocalPosition { get; }
        /// <summary>Gets the policy rejection recorded so far, if any.</summary>
        public PlacementRejection? Rejection { get; private set; }

        /// <summary>Rejects the placement request from inside its policy callback.</summary>
        /// <param name="reason">A nonblank explanation of at most 256 characters.</param>
        /// <remarks>The first rejection is recorded when several policies cancel the same request.</remarks>
        /// <exception cref="InvalidOperationException">The calling code is outside this request's policy callback.</exception>
        /// <exception cref="ArgumentException"><paramref name="reason"/> is blank or too long.</exception>
        public void Cancel(string reason)
        {
            var owner = _subscriber ?? throw new InvalidOperationException("Placement can be cancelled only during its policy callback.");
            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 256)
            {
                throw new ArgumentException("Provide a reason of 1–256 characters.", nameof(reason));
            }
            Rejection ??= new PlacementRejection(owner, reason);
        }

        internal void BeginCallback(ContentId owner) => _subscriber = owner;
        internal void EndCallback() => _subscriber = null;
    }

    /// <summary>Provides a typed event endpoint that a mod can subscribe to.</summary>
    /// <typeparam name="T">The context or payload passed to each subscriber.</typeparam>
    public readonly struct ModEvent<T> where T : class
    {
        private readonly EventStream<T> _stream;
        private readonly string _owner;

        internal ModEvent(EventStream<T> stream, string owner) => (_stream, _owner) = (stream, owner);

        /// <summary>Registers a callback on this endpoint.</summary>
        /// <param name="id">The local subscription ID, unique in this mod on this endpoint.</param>
        /// <param name="callback">The callback invoked on the game thread when this event is raised.</param>
        /// <param name="options">Callback priority and automatic disposal scope.</param>
        /// <returns>A handle to dispose on the game thread to unsubscribe early.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="callback"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The ID is in use, a world-scoped subscription has no opening or loaded world, or the call is on a different thread.</exception>
        public IDisposable Subscribe(string id, Action<T> callback, SubscriptionOptions options = default) =>
            _stream.Subscribe(new ContentId(_owner, id), callback, options);
    }

    /// <summary>Groups the event endpoints available to the mod.</summary>
    public sealed class ModEvents
    {
        internal ModEvents(GameplayServices services, string owner)
        {
            World = new WorldEvents(services, owner);
            Parts = new PartEvents(services, owner);
            Ships = new ShipEvents(services, owner);
            Players = new PlayerEvents(services, owner);
            Research = new ResearchEvents(services, owner);
            Resources = new ResourceEvents(services, owner);
        }

        /// <summary>Gets world lifecycle and save events.</summary>
        public WorldEvents World { get; }
        /// <summary>Gets part lifecycle, placement and interaction events.</summary>
        public PartEvents Parts { get; }
        /// <summary>Gets ship tracking events.</summary>
        public ShipEvents Ships { get; }
        /// <summary>Gets player tracking events.</summary>
        public PlayerEvents Players { get; }
        /// <summary>Gets research unlock events.</summary>
        public ResearchEvents Research { get; }
        /// <summary>Gets resource network and step events.</summary>
        public ResourceEvents Resources { get; }
    }

    /// <summary>Exposes world session lifecycle and save events.</summary>
    public sealed class WorldEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal WorldEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        /// <summary>Gets the event raised when the world session is established and begins opening.</summary>
        public ModEvent<WorldEvent> Opening => new(_services.Opening, _owner);
        /// <summary>Gets the event raised after the session is marked loaded.</summary>
        public ModEvent<WorldEvent> Loaded => new(_services.Loaded, _owner);
        /// <summary>Gets the event raised when a world fails to open.</summary>
        public ModEvent<WorldLoadFailedEvent> LoadFailed => new(_services.LoadFailed, _owner);
        /// <summary>Gets the authority event raised before the native world save.</summary>
        public ModEvent<WorldSavingEvent> BeforeSave => new(_services.BeforeSave, _owner);
        /// <summary>Gets the authority event raised after the world save succeeds.</summary>
        public ModEvent<WorldSavedEvent> Saved => new(_services.Saved, _owner);
        /// <summary>Gets the authority event raised when a world save fails.</summary>
        public ModEvent<WorldSaveFailedEvent> SaveFailed => new(_services.SaveFailed, _owner);
        /// <summary>Gets the event raised at the start of session teardown.</summary>
        public ModEvent<WorldEvent> Unloading => new(_services.Unloading, _owner);
        /// <summary>Gets the event raised after the session closes. Subscribe with framework lifetime to receive it.</summary>
        public ModEvent<WorldEvent> Unloaded => new(_services.Unloaded, _owner);
    }

    /// <summary>Exposes part lifecycle, placement policy, observation and interaction events.</summary>
    public sealed class PartEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal PartEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        /// <summary>Gets the authority callback for a proposed stateful part placement that passes native checks.</summary>
        /// <remarks>Call <see cref="PlacementRequest.Cancel"/> inside the callback to reject the placement.</remarks>
        public ModEvent<PlacementRequest> BeforePlacement => new(_services.BeforePlacement, _owner);
        /// <summary>Gets the authority event raised when native validation or a placement policy rejects a tracked request.</summary>
        public ModEvent<PlacementRejectedEvent> PlacementRejected => new(_services.PlacementRejected, _owner);
        /// <summary>Gets the authority event raised after a new part is placed.</summary>
        public ModEvent<PartPlacedEvent> Placed => new(_services.Placed, _owner);
        /// <summary>Gets the authority event raised for a restored part when its world finishes loading.</summary>
        public ModEvent<PartEvent> Loaded => new(_services.PartLoaded, _owner);
        /// <summary>Gets the authority event raised after a part is removed from tracking. The part view is already invalid.</summary>
        public ModEvent<PartEvent> Removed => new(_services.Removed, _owner);
        /// <summary>Gets the client event raised when a part first comes into local observation.</summary>
        public ModEvent<PartEvent> Observed => new(_services.Observed, _owner);
        /// <summary>Gets the client event raised after a part leaves local observation and its view is invalidated.</summary>
        public ModEvent<PartEvent> ObservationEnded => new(_services.ObservationEnded, _owner);
        /// <summary>Gets the event raised when the local player interacts with a tracked part.</summary>
        public ModEvent<PartInteractedEvent> Interacted => new(_services.PartInteracted, _owner);
        /// <summary>Gets the authority event raised for a destroyed part before its <see cref="Removed"/> event.</summary>
        public ModEvent<PartEvent> Destroyed => new(_services.Destroyed, _owner);
    }

    /// <summary>Exposes updates to which ships the world tracks.</summary>
    public sealed class ShipEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ShipEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        /// <summary>Gets the event raised for newly tracked and restored ships.</summary>
        public ModEvent<ShipTrackedEvent> Tracked => new(_services.ShipTracked, _owner);
        /// <summary>Gets the event raised after a ship leaves tracking and its view is invalidated.</summary>
        public ModEvent<ShipUntrackedEvent> Untracked => new(_services.ShipUntracked, _owner);
    }

    /// <summary>Exposes updates to which players the world tracks.</summary>
    public sealed class PlayerEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal PlayerEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        /// <summary>Gets the event raised when the world starts tracking a player.</summary>
        public ModEvent<PlayerEvent> Tracked => new(_services.PlayerTracked, _owner);
        /// <summary>Gets the event raised after the world stops tracking a player and invalidates its view.</summary>
        public ModEvent<PlayerEvent> Untracked => new(_services.PlayerUntracked, _owner);
    }

    /// <summary>Exposes authority-side research notifications.</summary>
    public sealed class ResearchEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ResearchEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        /// <summary>Gets the event raised when a technology transitions to researched on the authority.</summary>
        public ModEvent<ResearchUnlockedEvent> Unlocked => new(_services.ResearchUnlocked, _owner);
    }

    internal sealed class EventStream<T> where T : class
    {
        private readonly OrderedRegistrations<Action<T>> _handlers;
        private readonly GameplayServices _services;
        private readonly string _name;

        internal EventStream(GameplayServices services, string name)
        {
            (_services, _name) = (services, name);
            _handlers = new OrderedRegistrations<Action<T>>(services.CheckThread);
        }

        internal bool Any => _handlers.Any;

        internal IDisposable Subscribe(ContentId id, Action<T> callback, SubscriptionOptions options)
        {
            _services.CheckThread();
            if (callback == null)
            {
                throw new ArgumentNullException(nameof(callback));
            }
            return _handlers.Add(id, options.Priority, callback, _services.Scope(options.Lifetime));
        }

        internal void Publish(T context)
        {
            if (!Any)
            {
                return;
            }
            _services.CheckThread();
            var policy = context as PlacementRequest;
            var world = policy?.World as WorldView;
            world?.EnterPolicy();
            try
            {
                foreach (var entry in _handlers.Ordered)
                {
                    if (!entry.Active)
                    {
                        continue;
                    }
                    policy?.BeginCallback(entry.Id);
                    try
                    {
                        entry.Value(context);
                    }
                    catch (Exception error)
                    {
                        _services.Log($"Subscriber '{entry.Id}' failed in {_name}: {error}");
                        policy?.Cancel("A placement policy failed. Check the server log.");
                    }
                    finally
                    {
                        policy?.EndCallback();
                    }
                }
            }
            finally
            {
                world?.ExitPolicy();
            }
        }
    }
}
