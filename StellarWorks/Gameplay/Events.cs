using System.Numerics;
using StellarWorks.API;
using StellarWorks.Resources;

namespace StellarWorks.Gameplay
{
    public enum RegistrationLifetime { Framework, World }

    public readonly record struct SubscriptionOptions(int Priority = 0, RegistrationLifetime Lifetime = RegistrationLifetime.Framework);

    public sealed record WorldEvent(IWorld World);
    public sealed record WorldLoadFailedEvent(IWorld? World, SessionRole Role, string Reason);
    public sealed record WorldSavingEvent(IWorld World, string SaveName);
    public sealed record WorldSavedEvent(IWorld World, string SaveName, Guid Generation);
    public sealed record WorldSaveFailedEvent(IWorld World, string SaveName, string Reason);
    public sealed record ShipTrackedEvent(IWorld World, IShip Ship, bool IsRestoration);
    public sealed record ShipUntrackedEvent(IWorld World, IShip Ship);
    public sealed record PlayerEvent(IWorld World, IPlayer Player);
    public sealed record ResearchUnlockedEvent(IWorld World, ContentId ResearchId);
    public sealed record PartEvent(IWorld World, IPart Part);
    public sealed record PartInteractedEvent(IWorld World, IPart Part, IPlayer? Player);
    public sealed record PartPlacedEvent(IWorld World, IPart Part, IPlayer? Builder);
    public sealed record PlacementRejection(ContentId? Policy, string Reason);
    public sealed record PlacementRejectedEvent(PlacementRequest Request, PlacementRejection Rejection);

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

        public IWorld World { get; }
        public IShip Ship { get; }
        public IPlayer? Player { get; }
        public ContentId DefinitionId { get; }
        public Vector3 LocalPosition { get; }
        public PlacementRejection? Rejection { get; private set; }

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

    public readonly struct ModEvent<T> where T : class
    {
        private readonly EventStream<T> _stream;
        private readonly string _owner;

        internal ModEvent(EventStream<T> stream, string owner) => (_stream, _owner) = (stream, owner);

        public IDisposable Subscribe(string id, Action<T> callback, SubscriptionOptions options = default) =>
            _stream.Subscribe(new ContentId(_owner, id), callback, options);
    }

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

        public WorldEvents World { get; }
        public PartEvents Parts { get; }
        public ShipEvents Ships { get; }
        public PlayerEvents Players { get; }
        public ResearchEvents Research { get; }
        public ResourceEvents Resources { get; }
    }

    public sealed class WorldEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal WorldEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        public ModEvent<WorldEvent> Opening => new(_services.Opening, _owner);
        public ModEvent<WorldEvent> Loaded => new(_services.Loaded, _owner);
        public ModEvent<WorldLoadFailedEvent> LoadFailed => new(_services.LoadFailed, _owner);
        public ModEvent<WorldSavingEvent> BeforeSave => new(_services.BeforeSave, _owner);
        public ModEvent<WorldSavedEvent> Saved => new(_services.Saved, _owner);
        public ModEvent<WorldSaveFailedEvent> SaveFailed => new(_services.SaveFailed, _owner);
        public ModEvent<WorldEvent> Unloading => new(_services.Unloading, _owner);
        public ModEvent<WorldEvent> Unloaded => new(_services.Unloaded, _owner);
    }

    public sealed class PartEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal PartEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        public ModEvent<PlacementRequest> BeforePlacement => new(_services.BeforePlacement, _owner);
        public ModEvent<PlacementRejectedEvent> PlacementRejected => new(_services.PlacementRejected, _owner);
        public ModEvent<PartPlacedEvent> Placed => new(_services.Placed, _owner);
        public ModEvent<PartEvent> Loaded => new(_services.PartLoaded, _owner);
        public ModEvent<PartEvent> Removed => new(_services.Removed, _owner);
        public ModEvent<PartEvent> Observed => new(_services.Observed, _owner);
        public ModEvent<PartEvent> ObservationEnded => new(_services.ObservationEnded, _owner);
        public ModEvent<PartInteractedEvent> Interacted => new(_services.PartInteracted, _owner);
        public ModEvent<PartEvent> Destroyed => new(_services.Destroyed, _owner);
    }

    public sealed class ShipEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ShipEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        public ModEvent<ShipTrackedEvent> Tracked => new(_services.ShipTracked, _owner);
        public ModEvent<ShipUntrackedEvent> Untracked => new(_services.ShipUntracked, _owner);
    }

    public sealed class PlayerEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal PlayerEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
        public ModEvent<PlayerEvent> Tracked => new(_services.PlayerTracked, _owner);
        public ModEvent<PlayerEvent> Untracked => new(_services.PlayerUntracked, _owner);
    }

    public sealed class ResearchEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ResearchEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);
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
