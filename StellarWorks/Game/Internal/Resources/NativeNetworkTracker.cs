using Ships.Cables;
using Ships.Cables.Model;
using Ships.Interface.Model.Parts.Common;
using StellarWorks.Gameplay;
using StellarWorks.Resources;

namespace StellarWorks.Game.Internal.Resources
{
    internal sealed class NativeNetworkTracker : IDisposable
    {
        private readonly WorldView _world;
        private readonly Func<ResourceNetworkView> _create;
        private readonly Action<ResourcePortView> _changing;
        private readonly Dictionary<EntityPartSocket, ResourcePortView> _ports = new();
        private readonly Dictionary<uint, Entry> _groups = new();
        private readonly HashSet<uint> _dirty = new();
        private ConnectionGroupMap? _map;

        internal NativeNetworkTracker(WorldView world, Func<ResourceNetworkView> create, Action<ResourcePortView> changing) =>
            (_world, _create, _changing) = (world, create, changing);

        internal void Attach(ConnectionGroupMap map)
        {
            if (_map == map)
            {
                return;
            }
            ReleaseMap();
            _map = map;
            _map.OnConnectionGroupUpdated += Mark;
            foreach (var group in map.ConnectionGroups.Keys)
            {
                Mark(group);
            }
        }

        private void Mark(uint group) => _dirty.Add(group);

        internal void Add(EntityPartSocket socket, ResourcePortView port)
        {
            _ports.Add(socket, port);
            if (_map?.TryGetConnectionGroupWithSocket(socket, out var group) == true)
            {
                Mark(group.Id);
            }
        }

        internal void Remove(EntityPartSocket socket, ResourcePortView port)
        {
            if (!_ports.TryGetValue(socket, out var current) || !ReferenceEquals(current, port))
            {
                return;
            }
            _ports.Remove(socket);
            if (_map?.TryGetConnectionGroupWithSocket(socket, out var group) == true)
            {
                Mark(group.Id);
            }
            _changing(port);
            port.Join(null);
        }

        internal ResourceNetworkView? Find(uint group) => _groups.TryGetValue(group, out var entry) ? entry.View : null;

        internal bool HasGroup(EntityPartSocket socket) => _map?.TryGetConnectionGroupWithSocket(socket, out _) == true;

        internal void Refresh()
        {
            if (_map == null || _dirty.Count == 0)
            {
                return;
            }
            foreach (var id in _dirty)
            {
                var exists = _map.TryGetConnectionGroupWithId(id, out var group) && group.HasSockets;
                _groups.TryGetValue(id, out var entry);
                if (entry != null)
                {
                    foreach (var port in entry.Ports)
                    {
                        _changing(port);
                        if (ReferenceEquals(port.Network, entry.View))
                        {
                            port.Join(null);
                        }
                    }
                    if (!exists || !ReferenceEquals(entry.Native, group))
                    {
                        _world.Resources.Remove(entry.View);
                        _groups.Remove(id);
                        entry = null;
                    }
                }
                if (!exists)
                {
                    continue;
                }
                if (entry == null)
                {
                    _groups.Add(id, entry = new Entry(group, _world.Resources.Add(_create())));
                }
                var members = new List<ResourcePortView>();
                foreach (var socket in group.Sockets.Keys.OrderBy(socket => socket))
                {
                    if (!_ports.TryGetValue(socket, out var port) || !port.IsValid)
                    {
                        continue;
                    }
                    _changing(port);
                    port.Join(entry.View);
                    members.Add(port);
                }
                entry.Ports = members.ToArray();
                var linked = group.AllConnections.Any(connection => connection.Type != SocketConnectionType.RelayedByPart &&
                    connection.SocketA.HasValue && connection.SocketB.HasValue);
                entry.View.SetPorts(entry.Ports, linked);
            }
            _dirty.Clear();
        }

        private void ReleaseMap()
        {
            if (_map != null)
            {
                _map.OnConnectionGroupUpdated -= Mark;
            }
            _map = null;
            foreach (var entry in _groups.Values)
            {
                foreach (var port in entry.Ports)
                {
                    _changing(port);
                    port.Join(null);
                }
                _world.Resources.Remove(entry.View);
            }
            _groups.Clear();
            _dirty.Clear();
        }

        public void Dispose()
        {
            ReleaseMap();
            _ports.Clear();
        }

        private sealed record Entry(ConnectionGroup Native, ResourceNetworkView View)
        {
            internal ResourcePortView[] Ports { get; set; } = Array.Empty<ResourcePortView>();
        }
    }
}
