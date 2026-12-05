using System.Buffers.Binary;
using System.Text;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Object;
using FishNet.Serializing;
using FishNet.Transporting;
using Managers.Server.Network;
using StellarWorks.Networking;
using StellarWorks.Parts;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NetworkBridge
    {
        private const int ObservationLimit = 4096;
        private const int AddressBytes = 24;
        private const int PartFrameHeaderBytes = AddressBytes + 32;
        private MasterSyncGameObject? _master;
        private readonly Dictionary<PartAddress, HashSet<NetworkConnection>> _observers = new();
        private readonly Dictionary<PartAddress, Observation> _visible = new();
        private readonly LinkedList<PartAddress> _awaiting = new();
        private readonly HashSet<PartAddress> _dirty = new();
        private double _nextDirty, _nextObservations;


        internal static void DescribeInterest(PatchPlan plan)
        {
            var master = typeof(MasterSyncGameObject);
            var observer = PatchTargets.Getter(typeof(NetworkBehaviour), nameof(NetworkBehaviour.Observers), typeof(HashSet<NetworkConnection>));
            var sendBatch = PatchTargets.Method(master, "SendBatch", typeof(void),
                typeof(Managers.Server.Network.Model.UnreliableSyncData));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(sendBatch), observer);
            var full = PatchTargets.Method(typeof(MasterSync), "WriteFull", typeof(void), typeof(PooledWriter));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(full),
                PatchTargets.Getter(typeof(Ships.Services.ShipsServerTracker), nameof(Ships.Services.ShipsServerTracker.Ships),
                    typeof(IReadOnlyCollection<Ships.TrackedShipServer>)));
            plan.Add(PatchTargets.Method(master, nameof(MasterSyncGameObject.Awake), typeof(void)), typeof(NetworkBridge), postfix: nameof(MasterAwake));
            plan.Add(PatchTargets.Method(master, "OnDestroy", typeof(void)), typeof(NetworkBridge), prefix: nameof(MasterDestroyed));
        }

        private static void MasterAwake(MasterSyncGameObject __instance)
        {
            if (GameBootstrap.Current?.Network is { } bridge)
            {
                bridge._master = __instance;
            }
        }

        private static void MasterDestroyed(MasterSyncGameObject __instance)
        {
            if (GameBootstrap.Current?.Network is { } bridge && ReferenceEquals(bridge._master, __instance))
            {
                bridge._master = null;
            }
        }

        private bool InterestReady(NetworkManager network) =>
            _game.NetworkInterestAvailable && _master != null && _master.IsServerInitialized &&
            ReferenceEquals(_master.NetworkManager, network);

        private bool MasterObserves(NetworkManager network, NetworkConnection peer) =>
            peer.IsActive && peer.IsAuthenticated && InterestReady(network) &&
            _master!.Observers.TryGetValue(peer, out var observer) && ReferenceEquals(observer, peer);

        private void BindObservers(NativeWorld world)
        {
            world.StateChanged = address => _dirty.Add(address);
            world.ServerRemoved = address =>
            {
                _dirty.Remove(address);
                if (!_observers.Remove(address, out var watchers))
                {
                    return;
                }
                foreach (var watcher in watchers)
                {
                    if (!_approved.TryGetValue(watcher, out var session))
                    {
                        continue;
                    }
                    session.Observations.Remove(address);
                    session.PendingFrames.Remove(address);
                }
            };
            world.VisibilityChanged = (address, settings, visible) =>
            {
                if (visible)
                {
                    _visible.Add(address, new Observation(settings, _awaiting.AddLast(address)));
                    return;
                }
                if (!_visible.Remove(address, out var observation))
                {
                    return;
                }
                if (observation.Waiting.List != null)
                {
                    _awaiting.Remove(observation.Waiting);
                }
                if (_network is { IsClientStarted: true, IsServerStarted: false } network && _client != null)
                {
                    SendObservation(network, _client.Token, address, observation, false);
                }
            };
        }

        private void PumpObservers(NetworkManager network, NativeWorld world, double now)
        {
            if (network.IsClientStarted && _awaiting.Count != 0 && now >= _nextObservations)
            {
                _nextObservations = now + .125;
                var count = Math.Min(48, _awaiting.Count);
                for (var index = 0; index < count; index++)
                {
                    var node = _awaiting.First!;
                    _awaiting.RemoveFirst();
                    var observation = _visible[node.Value];
                    if (world.Authority && world.TryFrame(node.Value, observation.Settings, out var local))
                    {
                        world.ApplyFrame(node.Value, observation.Settings, local);
                        continue;
                    }
                    if (!world.Authority && _client != null && now >= observation.Retry)
                    {
                        observation.Retry = now + 1;
                        SendObservation(network, _client.Token, node.Value, observation, true);
                    }
                    _awaiting.AddLast(node);
                }
            }

            if (!world.Authority || now < _nextDirty)
            {
                return;
            }
            _nextDirty = now + .1;
            if (_dirty.Count != 0)
            {
                DispatchDirty(world);
            }

            foreach (var pair in _approved)
            {
                var session = pair.Value;
                if (session.Observations.Count == 0)
                {
                    continue;
                }
                if (!MasterObserves(network, pair.Key))
                {
                    RemoveObservers(pair.Key, session);
                    if (pair.Key.IsActive && pair.Key.IsAuthenticated)
                    {
                        network.ServerManager.Broadcast(pair.Key, new StellarWorksBroadcast(WireKind.ObservationsRevoked, session.Token, default),
                        true, Channel.Reliable);
                    }
                    continue;
                }
                if (session.PendingFrames.Count == 0)
                {
                    continue;
                }
                foreach (var address in session.PendingFrames.Take(64).ToArray())
                {
                    if (!session.Observations.TryGetValue(address, out var nonce) || !world.TryFrame(address, out var settings, out var frame))
                    {
                        RemoveObserver(pair.Key, session, address);
                        continue;
                    }
                    var bytes = Encoding.UTF8.GetByteCount(frame.Components);
                    if (bytes > NetworkWire.MaximumPartStateBytes)
                    {
                        RemoveObserver(pair.Key, session, address);
                        _game.Report($"Part {address} exceeds the replicated component frame limit.");
                        pair.Key.Disconnect(false);
                        break;
                    }
                    if (!session.FrameBudget.Take(now, 160, 256 * 1024, PartFrameHeaderBytes + bytes))
                    {
                        break;
                    }
                    SendPartFrame(network, pair.Key, session.Token, address, settings!.Value, nonce, frame, bytes);
                    session.PendingFrames.Remove(address);
                }
            }
        }

        private void DispatchDirty(NativeWorld world)
        {
            foreach (var address in _dirty.Take(128).ToArray())
            {
                _dirty.Remove(address);
                if (_visible.TryGetValue(address, out var local) && world.TryFrame(address, local.Settings, out var frame))
                {
                    world.ApplyFrame(address, local.Settings, frame);
                }
                if (!_observers.TryGetValue(address, out var watchers))
                {
                    continue;
                }
                foreach (var watcher in watchers)
                {
                    if (_approved.TryGetValue(watcher, out var session))
                    {
                        session.PendingFrames.Add(address);
                    }
                }
            }
        }

        private static void SendObservation(NetworkManager network, Guid token, PartAddress address, Observation observation, bool listen)
        {
            var bytes = new byte[AddressBytes + 1];
            WriteAddress(bytes, address, observation.Settings, observation.Nonce);
            bytes[AddressBytes] = listen ? (byte)1 : (byte)0;
            network.ClientManager.Broadcast(new StellarWorksBroadcast(WireKind.PartObservation, token, bytes), Channel.Reliable);
        }

        private void ReceivePartObservation(NetworkConnection sender, Connection session, ReadOnlySpan<byte> body)
        {
            if (body.Length != AddressBytes + 1 || body[AddressBytes] > 1)
            {
                RejectFrame(_network!, sender);
                return;
            }
            if (_game.World is not { Authority: true, View.State: Gameplay.WorldState.Loaded } world ||
                !session.ObservationBudget.Take(UnityEngine.Time.unscaledTimeAsDouble, 480, 32 * 1024, body.Length))
            {
                return;
            }

            ReadAddress(body, out var address, out var settings, out var nonce);
            if (nonce == Guid.Empty)
            {
                return;
            }
            if (body[AddressBytes] == 0)
            {
                if (session.Observations.TryGetValue(address, out var existing) && existing == nonce)
                {
                    RemoveObserver(sender, session, address);
                }
                return;
            }
            if (!MasterObserves(_network!, sender) || !world.HasManagedPart(address, settings))
            {
                return;
            }
            if (!session.Observations.ContainsKey(address))
            {
                if (session.Observations.Count >= ObservationLimit)
                {
                    return;
                }
                if (!_observers.TryGetValue(address, out var connections))
                {
                    _observers.Add(address, connections = new(NativeReference<NetworkConnection>.Instance));
                }
                connections.Add(sender);
            }
            session.Observations[address] = nonce;
            session.PendingFrames.Add(address);
        }

        private static void SendPartFrame(NetworkManager network, NetworkConnection connection, Guid token,
            PartAddress address, ushort settings, Guid nonce, ReplicatedPart frame, int length)
        {
            var bytes = new byte[PartFrameHeaderBytes + length];
            WriteAddress(bytes, address, settings, nonce);
            frame.Id.TryWriteBytes(bytes.AsSpan(AddressBytes, 16));
            frame.Ship.TryWriteBytes(bytes.AsSpan(AddressBytes + 16, 16));
            Encoding.UTF8.GetBytes(frame.Components.AsSpan(), bytes.AsSpan(PartFrameHeaderBytes));
            network.ServerManager.Broadcast(connection, new StellarWorksBroadcast(WireKind.PartState, token, bytes), true, Channel.Reliable);
        }

        private void ReceivePartFrame(ReadOnlySpan<byte> body)
        {
            if (body.Length <= PartFrameHeaderBytes || body.Length - PartFrameHeaderBytes > NetworkWire.MaximumPartStateBytes)
            {
                RejectFrame(_network!, null);
                return;
            }
            ReadAddress(body, out var address, out var settings, out var nonce);
            if (_game.World is not { Authority: false } world || !_visible.TryGetValue(address, out var observation) ||
                observation.Nonce != nonce || observation.Settings != settings)
            {
                return;
            }

            var id = new Guid(body.Slice(AddressBytes, 16));
            var ship = new Guid(body.Slice(AddressBytes + 16, 16));
            var components = RegistryTransfer.Utf8.GetString(body.Slice(PartFrameHeaderBytes));
            if (id == Guid.Empty || ship == Guid.Empty)
            {
                RejectFrame(_network!, null);
                return;
            }
            world.ApplyFrame(address, settings, new ReplicatedPart(id, ship, components));
            if (observation.Waiting.List != null)
            {
                _awaiting.Remove(observation.Waiting);
            }
        }

        private void RevokeVisualObservations()
        {
            if (_game.World is not { Authority: false } world)
            {
                return;
            }
            foreach (var pair in _visible)
            {
                world.ClearVisualFrame(pair.Key);
                var observation = pair.Value;
                observation.Nonce = Guid.NewGuid();
                observation.Retry = 0;
                if (observation.Waiting.List == null)
                {
                    _awaiting.AddLast(observation.Waiting);
                }
            }
        }

        private static void WriteAddress(Span<byte> target, PartAddress address, ushort settings, Guid nonce)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(target, address.Ship);
            BinaryPrimitives.WriteUInt16LittleEndian(target.Slice(4), address.Part);
            BinaryPrimitives.WriteUInt16LittleEndian(target.Slice(6), settings);
            nonce.TryWriteBytes(target.Slice(8, 16));
        }

        private static void ReadAddress(ReadOnlySpan<byte> source, out PartAddress address, out ushort settings, out Guid nonce)
        {
            address = new PartAddress(BinaryPrimitives.ReadUInt32LittleEndian(source), BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(4)));
            settings = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(6));
            nonce = new Guid(source.Slice(8, 16));
        }

        private void RemoveObserver(NetworkConnection peer, Connection session, PartAddress address)
        {
            session.PendingFrames.Remove(address);
            if (!session.Observations.Remove(address))
            {
                return;
            }
            if (_observers.TryGetValue(address, out var peers) && peers.Remove(peer) && peers.Count == 0)
            {
                _observers.Remove(address);
            }
        }

        private void RemoveObservers(NetworkConnection peer, Connection session)
        {
            foreach (var address in session.Observations.Keys)
            {
                if (_observers.TryGetValue(address, out var peers) && peers.Remove(peer) && peers.Count == 0)
                {
                    _observers.Remove(address);
                }
            }
            session.Observations.Clear();
            session.PendingFrames.Clear();
        }

        private void ClearObservers()
        {
            _observers.Clear();
            _visible.Clear();
            _awaiting.Clear();
            _dirty.Clear();
            _nextObservations = _nextDirty = 0;
        }

        private sealed class Observation
        {
            internal Observation(ushort settings, LinkedListNode<PartAddress> waiting) => (Settings, Waiting) = (settings, waiting);
            internal readonly ushort Settings;
            internal readonly LinkedListNode<PartAddress> Waiting;
            internal Guid Nonce = Guid.NewGuid();
            internal double Retry;
        }

        private struct LegacyBudget
        {
            private double _until;
            private int _frames, _bytes;
            internal bool Take(double now, int frames, int bytes, int incoming)
            {
                if (now >= _until)
                {
                    _until = now + 1;
                    _frames = _bytes = 0;
                }
                if (_frames >= frames || incoming > bytes - _bytes)
                {
                    return false;
                }
                _frames++;
                _bytes += incoming;
                return true;
            }
        }
    }
}
