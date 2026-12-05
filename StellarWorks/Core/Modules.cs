namespace StellarWorks.Core
{
    internal enum ModuleStatus { Available, Failed, DependencyUnavailable }

    internal sealed record ModuleResult(string Id, ModuleStatus Status, IReadOnlyList<string> Dependencies,
        string? MissingDependency = null, Exception? Error = null);

    internal sealed class Modules : IDisposable
    {
        private readonly Dictionary<string, IDisposable?> _active = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ModuleResult> _results = new(StringComparer.Ordinal);
        private readonly List<string> _started = new();
        private readonly Action<string> _log;

        internal Modules(Action<string> log) => _log = log;

        internal bool Start(string name, Func<IDisposable?> initialize, params string[] requires)
        {
            if (_results.ContainsKey(name))
            {
                throw new InvalidOperationException($"Module '{name}' was already configured.");
            }
            var dependencies = Array.AsReadOnly(requires.ToArray());
            var missing = requires.FirstOrDefault(dependency => !Active(dependency));
            if (missing != null)
            {
                _results.Add(name, new ModuleResult(name, ModuleStatus.DependencyUnavailable, dependencies, missing));
                _log($"Module '{name}' disabled because '{missing}' is unavailable.");
                return false;
            }

            try
            {
                _active.Add(name, initialize());
                _started.Add(name);
                _results.Add(name, new ModuleResult(name, ModuleStatus.Available, dependencies));
                _log($"Module '{name}' is ready.");
                return true;
            }
            catch (Exception error)
            {
                _results.Add(name, new ModuleResult(name, ModuleStatus.Failed, dependencies, Error: error));
                _log($"Module '{name}' failed: {error}");
                return false;
            }
        }

        internal bool Active(string name) => _active.ContainsKey(name);
        internal ModuleResult Result(string name) => _results[name];

        public void Dispose()
        {
            for (var index = _started.Count - 1; index >= 0; index--)
            {
                var name = _started[index];
                try
                {
                    _active[name]?.Dispose();
                }
                catch (Exception error)
                {
                    _log($"Module '{name}' shutdown failed: {error}");
                }
            }
            _active.Clear();
            _started.Clear();
        }
    }

    internal static class IntegrationTransaction
    {
        internal static IDisposable Start(Action apply, Action remove)
        {
            try
            {
                apply();
            }
            catch (Exception installation)
            {
                try
                {
                    remove();
                }
                catch (Exception rollback)
                {
                    throw new AggregateException("Integration installation and rollback failed.", installation, rollback);
                }
                throw;
            }
            return new Lifetime(remove);
        }

        private sealed class Lifetime : IDisposable
        {
            private Action? _remove;
            internal Lifetime(Action remove) => _remove = remove;
            public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
        }
    }
}
