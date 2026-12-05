using StellarWorks.Core;

namespace StellarWorks.API
{
    public readonly record struct ConsoleTextColor(byte Red, byte Green, byte Blue);

    public sealed class ModConsole
    {
        private readonly ConsoleService _service;
        private readonly string _owner;

        internal ModConsole(ConsoleService service, string owner) => (_service, _owner) = (service, owner);

        public void RegisterCommand(string name, Action<string> handler) => _service.Register(_owner, name, "No description provided.", handler);

        public void RegisterCommand(string name, string description, Action<string> handler) =>
            _service.Register(_owner, name, description, handler);

        public void WriteLine(string message, ConsoleTextColor? color = null) => _service.WriteLine(message, color);
    }
}
