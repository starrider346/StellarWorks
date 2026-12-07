namespace StellarWorks.API
{
    /// <summary>Writes messages to the game log under the mod's namespace.</summary>
    public sealed class ModLogger
    {
        private readonly string _owner;
        private readonly Action<string> _write;
        internal ModLogger(string owner, Action<string> write) => (_owner, _write) = (owner, write);

        /// <summary>Writes an informational message.</summary>
        /// <param name="message">The message to log.</param>
        public void Info(string message) => _write($"[{_owner}] {message}");
        /// <summary>Writes a message with a warning prefix.</summary>
        /// <param name="message">The warning to log.</param>
        public void Warning(string message) => _write($"[{_owner}] Warning: {message}");
        /// <summary>Writes a message with an error prefix.</summary>
        /// <param name="message">The error to log.</param>
        public void Error(string message) => _write($"[{_owner}] Error: {message}");
    }
}
