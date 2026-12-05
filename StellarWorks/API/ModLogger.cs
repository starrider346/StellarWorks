namespace StellarWorks.API
{
    public sealed class ModLogger
    {
        private readonly string _owner;
        private readonly Action<string> _write;
        internal ModLogger(string owner, Action<string> write) => (_owner, _write) = (owner, write);

        public void Info(string message) => _write($"[{_owner}] {message}");
        public void Warning(string message) => _write($"[{_owner}] Warning: {message}");
        public void Error(string message) => _write($"[{_owner}] Error: {message}");
    }
}
