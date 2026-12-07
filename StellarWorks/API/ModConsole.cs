using StellarWorks.Core;

namespace StellarWorks.API
{
    /// <summary>Represents the RGB color of a line of console text.</summary>
    /// <param name="Red">The red channel from 0 to 255.</param>
    /// <param name="Green">The green channel from 0 to 255.</param>
    /// <param name="Blue">The blue channel from 0 to 255.</param>
    public readonly record struct ConsoleTextColor(byte Red, byte Green, byte Blue);

    /// <summary>Registers commands and writes output for the local StellarWorks console.</summary>
    public sealed class ModConsole
    {
        private readonly ConsoleService _service;
        private readonly string _owner;

        internal ModConsole(ConsoleService service, string owner) => (_service, _owner) = (service, owner);

        /// <summary>Registers a console command with the default help description.</summary>
        /// <param name="name">The command name, unique across all mods.</param>
        /// <param name="handler">The game-thread callback that receives the text following the command name.</param>
        /// <remarks>Register commands on the game thread.</remarks>
        /// <exception cref="ArgumentException">The command name is invalid.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The command name is already registered or the call is on a different thread.</exception>
        public void RegisterCommand(string name, Action<string> handler) => _service.Register(_owner, name, "No description provided.", handler);

        /// <summary>Registers a console command with a description shown by <c>help</c>.</summary>
        /// <param name="name">The command name, unique across all mods.</param>
        /// <param name="description">A nonempty, single-line description of at most 1,024 characters.</param>
        /// <param name="handler">The game-thread callback that receives the text following the command name.</param>
        /// <remarks>Register commands on the game thread.</remarks>
        /// <exception cref="ArgumentException">The command name or description is invalid.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The command name is already registered or the call is on a different thread.</exception>
        public void RegisterCommand(string name, string description, Action<string> handler) =>
            _service.Register(_owner, name, description, handler);

        /// <summary>Writes a message to the local console's scrollback.</summary>
        /// <param name="message">The text to display. Line breaks separate entries, and text over 4,096 characters is truncated.</param>
        /// <param name="color">The foreground color, or <see langword="null"/> to use the default.</param>
        /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
        public void WriteLine(string message, ConsoleTextColor? color = null) => _service.WriteLine(message, color);
    }
}
