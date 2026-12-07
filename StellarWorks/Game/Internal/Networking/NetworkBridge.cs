using System.Reflection;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Server;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using FishNet.Transporting.Yak;
using StellarWorks.Gameplay;
using StellarWorks.Networking;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NetworkBridge : IDisposable
    {
        private const int InvalidFrameLimit = 12;
        private readonly GameBootstrap _game;
        private readonly MethodInfo _authenticate = PatchTargets.Method(typeof(ServerManager), "ClientAuthenticated",
            typeof(void), typeof(NetworkConnection));
        private readonly Dictionary<NetworkConnection, Pending> _pending = new(NativeReference<NetworkConnection>.Instance);
        private readonly Dictionary<NetworkConnection, Connection> _approved = new(NativeReference<NetworkConnection>.Instance);
        private NetworkManager? _network;
        private NetworkConnection? _completing;
        private RegistryTransfer.Receiver _receiver = new();
        private Manifest? _manifest;
        private ClientSession? _client;
        private Guid _incomingToken;
        private double _incomingExpiry;
        private int _authenticationCursor, _invalidClientFrames;
        private bool _wasConnected;

        internal NetworkBridge(GameBootstrap game)
        {
            _game = game;
            NetworkWire.RegisterWriter();
        }


        internal void Describe(PatchPlan plan)
        {
            PatchTargets.Getter(typeof(NetworkConnection), nameof(NetworkConnection.TransportIndex), typeof(int));
            PatchTargets.Getter(typeof(FishNet.Managing.Client.ClientManager), "Started", typeof(bool));
            PatchTargets.Method(typeof(Multipass), nameof(Multipass.GetTransport), typeof(Transport), typeof(int));
            PatchTargets.Method(typeof(Yak), nameof(Yak.GetConnectionState), typeof(LocalConnectionState), typeof(bool));
            plan.Add(_authenticate, typeof(NetworkBridge), prefix: nameof(Gate));
            NetworkWire.Describe(plan);
        }

        internal static NetworkManager? FindNetwork()
        {
            NetworkManager? first = null;
            foreach (var manager in NetworkManager.Instances)
            {
                if (manager == null)
                {
                    continue;
                }
                if (manager.IsServerStarted || manager.ClientManager.Started)
                {
                    return manager;
                }
                first ??= manager;
            }
            return first;
        }

        internal void Bind(NativeWorld world)
        {
            _wasConnected = _network != null && (world.Authority ? _network.IsServerStarted : _network.ClientManager.Started);
            _manifest = null;
            BindObservers(world);
        }

        internal void Update()
        {
            var selected = FindNetwork();
            if (!ReferenceEquals(selected, _network) && _wasConnected && _game.World != null)
            {
                _game.EndWorld();
            }
            Attach(selected);
            var network = _network;
            var active = _game.World;
            var connected = active != null && network != null &&
                (active.Authority ? network.IsServerStarted : network.ClientManager.Started);
            if (_wasConnected && !connected && active != null)
            {
                _game.EndWorld();
            }
            _wasConnected = connected;
            if (network == null)
            {
                return;
            }

            var now = Time.unscaledTimeAsDouble;
            if (_pending.Count != 0)
            {
                PumpAuthentication(network, now);
            }
            if (_incomingToken != Guid.Empty && _client == null && now > _incomingExpiry)
            {
                _incomingToken = Guid.Empty;
                _receiver = new RegistryTransfer.Receiver();
                _game.FailLoad(SessionRole.Client, "Timed out receiving the StellarWorks registry.");
            }
            if (_game.World is not { View.State: WorldState.Loaded } world)
            {
                return;
            }
            PumpObservers(network, world, now);
        }

        internal void Receive(NetworkManager manager, WireKind kind, Guid token, ReadOnlyMemory<byte> body,
            Channel channel, NetworkConnection? sender)
        {
            if (!ReferenceEquals(_network, manager))
            {
                return;
            }
            try
            {
                if (sender != null)
                {
                    if (kind == WireKind.ManifestAck && channel == Channel.Reliable)
                    {
                        ReceiveAck(manager.ServerManager, sender, token, body.Span);
                        return;
                    }
                    if (!_approved.TryGetValue(sender, out var session) || !sender.IsActive || !sender.IsAuthenticated ||
                        session.Token != token)
                    {
                        return;
                    }
                    if (kind == WireKind.PartObservation && channel == Channel.Reliable)
                    {
                        ReceivePartObservation(sender, session, body.Span);
                    }
                    else if (kind == WireKind.CraftRequest && channel == Channel.Reliable)
                    {
                        ReceiveCraftRequest(manager, sender, session, body.Span);
                    }
                    else
                    {
                        RejectFrame(manager, sender);
                    }
                    return;
                }

                if (kind == WireKind.Manifest && channel == Channel.Reliable)
                {
                    ReceiveChunk(manager, token, body.Span);
                    return;
                }
                if (_client?.Token != token)
                {
                    return;
                }
                if (kind == WireKind.PartState && channel == Channel.Reliable)
                {
                    ReceivePartFrame(body.Span);
                }
                else if (kind == WireKind.ObservationsRevoked && channel == Channel.Reliable && body.IsEmpty)
                {
                    RevokeVisualObservations();
                }
                else if (kind == WireKind.CraftResult && channel == Channel.Reliable)
                {
                    ReceiveCraftResult(manager, body.Span);
                }
                else
                {
                    RejectFrame(manager, null);
                }
            }
            catch (Exception error)
            {
                _game.Report($"StellarWorks could not process a native network frame: {error}");
                if (sender != null)
                {
                    sender.Disconnect(false);
                }
                else
                {
                    _game.FailLoad(SessionRole.Client, "The server's StellarWorks network state could not be applied.");
                }
            }
        }

        internal void RejectFrame(NetworkManager manager, NetworkConnection? connection)
        {
            if (!ReferenceEquals(_network, manager))
            {
                return;
            }
            if (connection == null)
            {
                if (++_invalidClientFrames == InvalidFrameLimit)
                {
                    _game.FailWorld("The server sent repeated invalid StellarWorks network frames.");
                }
                return;
            }
            var invalid = _approved.TryGetValue(connection, out var active) ? ++active.InvalidFrames :
                _pending.TryGetValue(connection, out var pending) ? ++pending.InvalidFrames : 0;
            if (invalid == InvalidFrameLimit)
            {
                _game.Report("Disconnected a peer after repeated malformed StellarWorks frames.");
                connection.Disconnect(false);
            }
        }

        private void Attach(NetworkManager? network)
        {
            if (ReferenceEquals(network, _network))
            {
                return;
            }
            if (_network != null)
            {
                _network.ServerManager.OnRemoteConnectionState -= RemoteState;
                _network.ClientManager.OnClientConnectionState -= ClientState;
            }
            Reset();
            _network = network;
            if (_network == null)
            {
                return;
            }
            _network.ServerManager.OnRemoteConnectionState += RemoteState;
            _network.ClientManager.OnClientConnectionState += ClientState;
        }

        private void RemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState != RemoteConnectionState.Stopped)
            {
                return;
            }
            _pending.Remove(connection);
            if (!_approved.Remove(connection, out var active))
            {
                return;
            }
            RemoveObservers(connection, active);
        }

        private void ClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Stopped)
            {
                return;
            }
            _client = null;
            _incomingToken = Guid.Empty;
            _receiver = new RegistryTransfer.Receiver();
            _invalidClientFrames = 0;
            _game.EndLocalInterfaceSession();
        }

        internal void Reset()
        {
            _pending.Clear();
            _approved.Clear();
            ClearObservers();
            _receiver = new RegistryTransfer.Receiver();
            _client = null;
            _manifest = null;
            _incomingToken = Guid.Empty;
            _incomingExpiry = 0;
            _invalidClientFrames = 0;
            _authenticationCursor = 0;
            _wasConnected = false;
        }

        public void Dispose() => Attach(null);

        private sealed class Connection
        {
            internal Connection(Guid token) => Token = token;
            internal readonly Guid Token;
            internal int InvalidFrames;
            internal readonly Dictionary<PartAddress, Guid> Observations = new();
            internal readonly HashSet<PartAddress> PendingFrames = new();
            internal LegacyBudget ObservationBudget, FrameBudget, CraftBudget;
            internal ulong LastCraftRequest;
        }
    }
}
