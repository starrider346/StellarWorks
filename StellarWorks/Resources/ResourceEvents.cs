using StellarWorks.Gameplay;

namespace StellarWorks.Resources
{
    public sealed record ResourceConnectionChangedEvent(IWorld World, IResourcePort Port,
        EntityHandle? PreviousNetwork, EntityHandle? Network, bool WasConnected, bool IsConnected);

    public sealed record PowerSupplyChangedEvent(IWorld World, IResourcePort Port, PowerSupply Previous,
        PowerSupply Supply, bool IsOperational, float DeliveredWatts);

    public sealed record SignalValueChangedEvent(IWorld World, IResourcePort Port, SignalReading Previous, SignalReading Reading);

    public sealed record FluidTransferChangedEvent(IWorld World, IResourcePort Port, IResourcePort? Outlet,
        bool WasTransferring, float RatePerSecond)
    {
        public bool IsTransferring => RatePerSecond > 0;
    }

    public sealed class ResourceEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ResourceEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);

        public ModEvent<ResourceConnectionChangedEvent> ConnectionChanged => new(_services.ResourceConnection, _owner);
        public ModEvent<PowerSupplyChangedEvent> PowerSupplyChanged => new(_services.PowerSupply, _owner);
        public ModEvent<SignalValueChangedEvent> SignalValueChanged => new(_services.SignalValue, _owner);
        public ModEvent<FluidTransferChangedEvent> FluidTransferChanged => new(_services.FluidTransfer, _owner);
        public ModEvent<ResourceStep> BeforePower => new(_services.BeforePower, _owner);
        public ModEvent<ResourceStep> BeforeFluidBalance => new(_services.BeforeFluidBalance, _owner);
    }
}
