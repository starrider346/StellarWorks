using StellarWorks.Gameplay;

namespace StellarWorks.Parts
{
    internal sealed class PartRuntime : IDisposable
    {
        private readonly HashSet<PartInstance> _parts = new();
        private readonly Dictionary<(bool, uint), HashSet<PartInstance.RuntimeComponent>> _ticks = new();
        private readonly List<PartInstance.RuntimeComponent> _buffer = new();
        internal Action<string> Log { get; }
        internal Action<PartInstance>? ReplicationChanged { get; set; }
        internal Action? AssertResourceControl { get; set; }
        internal WorldView? Session { get; init; }

        internal PartRuntime(Action<string> log) => Log = log;

        internal void Add(PartInstance part, IEnumerable<PartInstance.RuntimeComponent> components)
        {
            _parts.Add(part);
            foreach (var component in components)
            {
                if (!component.Descriptor.Options.Tick)
                {
                    continue;
                }
                var key = (part.Authority, part.Group);
                if (!_ticks.TryGetValue(key, out var instances))
                {
                    _ticks.Add(key, instances = new());
                }
                instances.Add(component);
            }
        }

        internal void Remove(PartInstance part, IEnumerable<PartInstance.RuntimeComponent> components)
        {
            _parts.Remove(part);
            var key = (part.Authority, part.Group);
            if (!_ticks.TryGetValue(key, out var instances))
            {
                return;
            }
            foreach (var component in components)
            {
                instances.Remove(component);
            }
            if (instances.Count == 0)
            {
                _ticks.Remove(key);
            }
        }

        internal void Tick(bool authority, uint group, float deltaTime)
        {
            if (!_ticks.TryGetValue((authority, group), out var instances))
            {
                return;
            }
            _buffer.AddRange(instances);
            try
            {
                foreach (var component in _buffer)
                {
                    if (instances.Contains(component))
                    {
                        component.Tick(deltaTime);
                    }
                    if (!component.Enabled)
                    {
                        instances.Remove(component);
                    }
                }
            }
            finally
            {
                _buffer.Clear();
                if (instances.Count == 0 && _ticks.TryGetValue((authority, group), out var current) &&
                    ReferenceEquals(current, instances))
                {
                    _ticks.Remove((authority, group));
                }
            }
        }

        public void Dispose()
        {
            foreach (var part in _parts.ToArray())
            {
                part.End(destroyed: false);
            }
            _ticks.Clear();
        }
    }
}
