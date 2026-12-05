using StellarWorks.Core;
using StellarWorks.Resources;

namespace StellarWorks.Gameplay
{
    internal sealed class GameplayServices : IDisposable
    {
        private readonly Framework _framework;
        private readonly RegistrationScope _lifetime = new();

        internal GameplayServices(Framework framework)
        {
            _framework = framework;
            Opening = Create<WorldEvent>("World.Opening");
            Loaded = Create<WorldEvent>("World.Loaded");
            LoadFailed = Create<WorldLoadFailedEvent>("World.LoadFailed");
            BeforeSave = Create<WorldSavingEvent>("World.BeforeSave");
            Saved = Create<WorldSavedEvent>("World.Saved");
            SaveFailed = Create<WorldSaveFailedEvent>("World.SaveFailed");
            Unloading = Create<WorldEvent>("World.Unloading");
            Unloaded = Create<WorldEvent>("World.Unloaded");
            ShipTracked = Create<ShipTrackedEvent>("Ships.Tracked");
            ShipUntracked = Create<ShipUntrackedEvent>("Ships.Untracked");
            BeforePlacement = Create<PlacementRequest>("Parts.BeforePlacement");
            PlacementRejected = Create<PlacementRejectedEvent>("Parts.PlacementRejected");
            Placed = Create<PartPlacedEvent>("Parts.Placed");
            PartLoaded = Create<PartEvent>("Parts.Loaded");
            Removed = Create<PartEvent>("Parts.Removed");
            Observed = Create<PartEvent>("Parts.Observed");
            ObservationEnded = Create<PartEvent>("Parts.ObservationEnded");
            PartInteracted = Create<PartInteractedEvent>("Parts.Interacted");
            Destroyed = Create<PartEvent>("Parts.Destroyed");
            PlayerTracked = Create<PlayerEvent>("Players.Tracked");
            PlayerUntracked = Create<PlayerEvent>("Players.Untracked");
            ResearchUnlocked = Create<ResearchUnlockedEvent>("Research.Unlocked");
            ResourceConnection = Create<ResourceConnectionChangedEvent>("Resources.ConnectionChanged");
            PowerSupply = Create<PowerSupplyChangedEvent>("Resources.PowerSupplyChanged");
            SignalValue = Create<SignalValueChangedEvent>("Resources.SignalValueChanged");
            FluidTransfer = Create<FluidTransferChangedEvent>("Resources.FluidTransferChanged");
            BeforePower = Create<ResourceStep>("Resources.BeforePower");
            BeforeFluidBalance = Create<ResourceStep>("Resources.BeforeFluidBalance");
        }

        internal EventStream<WorldEvent> Opening { get; }
        internal EventStream<WorldEvent> Loaded { get; }
        internal EventStream<WorldLoadFailedEvent> LoadFailed { get; }
        internal EventStream<WorldSavingEvent> BeforeSave { get; }
        internal EventStream<WorldSavedEvent> Saved { get; }
        internal EventStream<WorldSaveFailedEvent> SaveFailed { get; }
        internal EventStream<WorldEvent> Unloading { get; }
        internal EventStream<WorldEvent> Unloaded { get; }
        internal EventStream<ShipTrackedEvent> ShipTracked { get; }
        internal EventStream<ShipUntrackedEvent> ShipUntracked { get; }
        internal EventStream<PlacementRequest> BeforePlacement { get; }
        internal EventStream<PlacementRejectedEvent> PlacementRejected { get; }
        internal EventStream<PartPlacedEvent> Placed { get; }
        internal EventStream<PartEvent> PartLoaded { get; }
        internal EventStream<PartEvent> Removed { get; }
        internal EventStream<PartEvent> Observed { get; }
        internal EventStream<PartEvent> ObservationEnded { get; }
        internal EventStream<PartInteractedEvent> PartInteracted { get; }
        internal EventStream<PartEvent> Destroyed { get; }
        internal EventStream<PlayerEvent> PlayerTracked { get; }
        internal EventStream<PlayerEvent> PlayerUntracked { get; }
        internal EventStream<ResearchUnlockedEvent> ResearchUnlocked { get; }
        internal EventStream<ResourceConnectionChangedEvent> ResourceConnection { get; }
        internal EventStream<PowerSupplyChangedEvent> PowerSupply { get; }
        internal EventStream<SignalValueChangedEvent> SignalValue { get; }
        internal EventStream<FluidTransferChangedEvent> FluidTransfer { get; }
        internal EventStream<ResourceStep> BeforePower { get; }
        internal EventStream<ResourceStep> BeforeFluidBalance { get; }

        internal void Log(string message) => _framework.Log(message);
        internal void CheckThread() => _framework.CheckThread();

        internal RegistrationScope Scope(RegistrationLifetime lifetime)
        {
            CheckThread();
            return lifetime switch
            {
                RegistrationLifetime.Framework => _lifetime,
                RegistrationLifetime.World when _framework.World?.View is { State: WorldState.Opening or WorldState.Loaded } view => view.Scope,
                RegistrationLifetime.World => throw new InvalidOperationException("A world-scoped registration needs an active world."),
                _ => throw new ArgumentOutOfRangeException(nameof(lifetime))
            };
        }

        private EventStream<T> Create<T>(string name) where T : class => new(this, name);
        public void Dispose() => _lifetime.Close();
    }
}
