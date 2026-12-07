using StellarWorks.Gameplay;

namespace StellarWorks.Resources
{
    /// <summary>Reports a change to a resource port's network or connection state.</summary>
    /// <param name="World">The world that observed the change.</param>
    /// <param name="Port">The affected port.</param>
    /// <param name="PreviousNetwork">The former network handle, if present.</param>
    /// <param name="Network">The current network handle, if present.</param>
    /// <param name="WasConnected">Whether the port was connected before the change.</param>
    /// <param name="IsConnected">Whether the port is connected now.</param>
    public sealed record ResourceConnectionChangedEvent(IWorld World, IResourcePort Port,
        EntityHandle? PreviousNetwork, EntityHandle? Network, bool WasConnected, bool IsConnected);

    /// <summary>Reports a change in how a power consumer is supplied.</summary>
    /// <param name="World">The authoritative world running the power simulation.</param>
    /// <param name="Port">The consumer's power input.</param>
    /// <param name="Previous">The previous supply classification.</param>
    /// <param name="Supply">The current supply classification.</param>
    /// <param name="IsOperational">Whether delivered power now meets the consumer's operating threshold.</param>
    /// <param name="DeliveredWatts">The power received in the latest step, in watts.</param>
    public sealed record PowerSupplyChangedEvent(IWorld World, IResourcePort Port, PowerSupply Previous,
        PowerSupply Supply, bool IsOperational, float DeliveredWatts);

    /// <summary>Reports a change to the value or presence of a signal at an input.</summary>
    /// <param name="World">The authoritative world running the signal simulation.</param>
    /// <param name="Port">The signal input port.</param>
    /// <param name="Previous">The reading before the change.</param>
    /// <param name="Reading">The current reading.</param>
    public sealed record SignalValueChangedEvent(IWorld World, IResourcePort Port, SignalReading Previous, SignalReading Reading);

    /// <summary>Reports that a fluid producer, consumer or pump started or stopped transferring fluid.</summary>
    /// <param name="World">The authoritative world running the fluid simulation.</param>
    /// <param name="Port">The port used for the transfer, or the inlet for a pump.</param>
    /// <param name="Outlet">The pump's outlet, when the transfer is for a pump.</param>
    /// <param name="WasTransferring">Whether the component was transferring fluid before the change.</param>
    /// <param name="RatePerSecond">The current transfer rate in game fluid units per second.</param>
    public sealed record FluidTransferChangedEvent(IWorld World, IResourcePort Port, IResourcePort? Outlet,
        bool WasTransferring, float RatePerSecond)
    {
        /// <summary>Gets whether the current transfer rate is positive.</summary>
        public bool IsTransferring => RatePerSecond > 0;
    }

    /// <summary>Exposes resource network notifications and authority-side simulation callbacks.</summary>
    public sealed class ResourceEvents
    {
        private readonly GameplayServices _services;
        private readonly string _owner;
        internal ResourceEvents(GameplayServices services, string owner) => (_services, _owner) = (services, owner);

        /// <summary>Gets the event raised when a resource port changes networks or connection state.</summary>
        public ModEvent<ResourceConnectionChangedEvent> ConnectionChanged => new(_services.ResourceConnection, _owner);
        /// <summary>Gets the authority event raised when a power consumer's supply or operational state changes.</summary>
        public ModEvent<PowerSupplyChangedEvent> PowerSupplyChanged => new(_services.PowerSupply, _owner);
        /// <summary>Gets the authority event raised when a signal input's reading changes.</summary>
        public ModEvent<SignalValueChangedEvent> SignalValueChanged => new(_services.SignalValue, _owner);
        /// <summary>Gets the authority event raised when a fluid transfer starts or stops.</summary>
        public ModEvent<FluidTransferChangedEvent> FluidTransferChanged => new(_services.FluidTransfer, _owner);
        /// <summary>Gets the authority callback before power allocation in a coupled fluid and power step.</summary>
        /// <remarks>Changes to power controls in this callback can affect allocation in the same step.</remarks>
        public ModEvent<ResourceStep> BeforePower => new(_services.BeforePower, _owner);
        /// <summary>Gets the authority callback after built-in transfers and before the native fluid balance for the same step.</summary>
        /// <remarks>Use this callback to settle custom transfers or submit thrust for the step.</remarks>
        public ModEvent<ResourceStep> BeforeFluidBalance => new(_services.BeforeFluidBalance, _owner);
    }
}
