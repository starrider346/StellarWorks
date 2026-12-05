using System.Buffers.Binary;
using System.Text;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Server;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using FishNet.Transporting.Yak;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StellarWorks.Content;
using StellarWorks.Gameplay;
using StellarWorks.Networking;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NetworkBridge
    {
        private const int MaximumPeers = 32;
        private const double AuthenticationSeconds = 25;
        private const int AckDigestBytes = 64;
        private const int AckReservedBytes = 2;
        private const int AckReasonOffset = AckDigestBytes + AckReservedBytes;

        private static bool Gate(ServerManager __instance, NetworkConnection __0) =>
            GameBootstrap.Current is not { } game || (game.Ready && game.Network!.Authenticate(__instance, __0));

        private bool Authenticate(ServerManager server, NetworkConnection connection)
        {
            Attach(server.NetworkManager);
            if (ReferenceEquals(_completing, connection))
            {
                return true;
            }
            if (_approved.ContainsKey(connection) || _pending.ContainsKey(connection))
            {
                return false;
            }
            if (_approved.Count + _pending.Count >= MaximumPeers)
            {
                connection.Disconnect(false);
                return false;
            }
            _pending.Add(connection, new Pending(Time.unscaledTimeAsDouble + AuthenticationSeconds));
            return false;
        }

        private void PumpAuthentication(NetworkManager network, double now)
        {
            var budget = 32768;
            var items = _pending.ToArray();
            for (var step = 0; step < items.Length; step++)
            {
                var pair = items[(_authenticationCursor + step) % items.Length];
                var connection = pair.Key;
                var pending = pair.Value;
                if (!connection.IsActive || now > pending.Expires)
                {
                    _pending.Remove(connection);
                    if (connection.IsActive)
                    {
                        _game.Report($"StellarWorks peer did not complete protocol {RegistryTransfer.Protocol} over {TransportFor(network, connection)?.GetType().Name}. Check installed framework and mods.");
                        connection.Disconnect(false);
                    }
                    continue;
                }
                if (_game.World is not { Authority: true, View.State: WorldState.Loaded } world ||
                    _game.Factory.ManifestDigest == null)
                {
                    continue;
                }

                if (TransportFor(network, connection) is Yak local)
                {
                    if (local.GetConnectionState(server: false) != LocalConnectionState.Started)
                    {
                        continue;
                    }
                    _pending.Remove(connection);
                    if (CompleteAuthentication(network.ServerManager, connection, new Connection(pending.Token)) && _client == null)
                    {
                        _client = new ClientSession(pending.Token, null, null);
                    }
                    continue;
                }

                if (_game.Factory.Settings.Count != 0 && !InterestReady(network))
                {
                    if (_game.NetworkInterestAvailable && _master == null)
                    {
                        continue;
                    }
                    _game.Report("Remote custom part replication requires the active native master observer contract.");
                    _pending.Remove(connection);
                    connection.Disconnect(false);
                    continue;
                }

                var manifest = _manifest ??= BuildManifest(world, network);
                if (pending.Ticket.Digest == null)
                {
                    pending.Ticket.SetDigest(manifest.Digest);
                }
                if (pending.Cursor == manifest.Chunks.Length)
                {
                    if (now < pending.Retry)
                    {
                        continue;
                    }
                    pending.Cursor = 0;
                }
                var peerBudget = Math.Min(8192, budget);
                while (pending.Cursor < manifest.Chunks.Length && peerBudget >= manifest.Chunks[pending.Cursor].Length)
                {
                    var chunk = manifest.Chunks[pending.Cursor++];
                    network.ServerManager.Broadcast(connection, new StellarWorksBroadcast(WireKind.Manifest, pending.Token, chunk), false, Channel.Reliable);
                    peerBudget -= chunk.Length;
                    budget -= chunk.Length;
                }
                if (pending.Cursor == manifest.Chunks.Length)
                {
                    pending.Ticket.MarkSent();
                    pending.Retry = now + 2;
                }
            }
            _authenticationCursor = (_authenticationCursor + 1) % items.Length;
        }

        private Manifest BuildManifest(NativeWorld world, NetworkManager network)
        {
            var payload = new JObject
            {
                ["protocol"] = RegistryTransfer.Protocol,
                ["world"] = world.Id.ToString("N"),
                ["content"] = _game.Factory.ManifestDigest,
                ["mappings"] = RegistryMappings.WriteWire(_game.Definitions.Mappings.Rows)
            };
            var bytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
            var digest = RegistryTransfer.Digest(bytes);
            var digestBytes = Encoding.ASCII.GetBytes(digest);
            var mtu = network.TransportManager.GetLowestMTU((byte)Channel.Reliable);
            var chunks = RegistryTransfer.Split(bytes, Math.Min(NetworkWire.MaximumChunkBytes, mtu - 256));
            var frames = new byte[chunks.Length][];
            for (var index = 0; index < frames.Length; index++)
            {
                var body = frames[index] = new byte[72 + chunks[index].Length];
                digestBytes.CopyTo(body, 0);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(64), index);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(68), chunks.Length);
                chunks[index].CopyTo(body, 72);
            }
            return new Manifest(digest, frames);
        }

        private static Transport? TransportFor(NetworkManager network, NetworkConnection connection)
        {
            var transport = network.TransportManager.Transport;
            return transport is Multipass multipass ? multipass.GetTransport(connection.TransportIndex) : transport;
        }

        private void ReceiveChunk(NetworkManager network, Guid token, ReadOnlySpan<byte> body)
        {
            if (body.Length is <= 72 or > 72 + NetworkWire.MaximumChunkBytes)
            {
                RejectFrame(network, null);
                return;
            }
            if (_client != null && _client.Token != token)
            {
                return;
            }
            if (_incomingToken != Guid.Empty && _incomingToken != token)
            {
                return;
            }
            var digest = Encoding.ASCII.GetString(body.Slice(0, 64));
            if (!RegistryTransfer.IsDigest(digest))
            {
                RejectFrame(network, null);
                return;
            }
            if (_client is { Digest: { } completed } existing)
            {
                if (digest == completed && !network.IsClientStarted && existing.Ack != null)
                {
                    network.ClientManager.Broadcast(new StellarWorksBroadcast(WireKind.ManifestAck, token, existing.Ack), Channel.Reliable);
                }
                return;
            }
            if (_incomingToken == Guid.Empty)
            {
                _incomingToken = token;
                _incomingExpiry = Time.unscaledTimeAsDouble + AuthenticationSeconds;
            }

            try
            {
                var index = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(64));
                var count = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(68));
                var payload = _receiver.Add(token.ToString("N"), digest, index, count, body.Slice(72).ToArray());
                if (payload == null)
                {
                    return;
                }
                var (world, content, mappings) = RegistryTransfer.ReadManifest(payload);
                _game.AcceptRemote(world, content, mappings);
                var ack = MakeAck(digest, null);
                _client = new ClientSession(token, digest, ack);
                _receiver = new RegistryTransfer.Receiver();
                network.ClientManager.Broadcast(new StellarWorksBroadcast(WireKind.ManifestAck, token, ack), Channel.Reliable);
            }
            catch (Exception error)
            {
                var reason = error is InvalidDataException ? error.Message : "Invalid StellarWorks registry manifest.";
                _game.Report($"StellarWorks handshake rejected: {error}");
                network.ClientManager.Broadcast(new StellarWorksBroadcast(WireKind.ManifestAck, token, MakeAck(digest, reason)),
                    Channel.Reliable);
                _game.FailLoad(SessionRole.Client, reason);
            }
        }

        private static byte[] MakeAck(string digest, string? error)
        {
            var reason = error == null ? Array.Empty<byte>() : RegistryTransfer.Utf8.GetBytes(error);
            if (reason.Length > NetworkWire.MaximumReasonBytes)
            {
                reason = Encoding.ASCII.GetBytes("StellarWorks content or protocol differs. Check the client compatibility report.");
            }
            var bytes = new byte[AckReasonOffset + reason.Length];
            Encoding.ASCII.GetBytes(digest).CopyTo(bytes, 0);
            reason.CopyTo(bytes, AckReasonOffset);
            return bytes;
        }

        private void ReceiveAck(ServerManager server, NetworkConnection connection, Guid token, ReadOnlySpan<byte> body)
        {
            if (!_pending.TryGetValue(connection, out var pending) || pending.Token != token)
            {
                return;
            }
            if (body.Length is < AckReasonOffset or > AckReasonOffset + NetworkWire.MaximumReasonBytes ||
                body[AckDigestBytes] != 0 || body[AckDigestBytes + 1] != 0)
            {
                RejectFrame(server.NetworkManager, connection);
                return;
            }
            var digest = Encoding.ASCII.GetString(body.Slice(0, AckDigestBytes));
            if (!RegistryTransfer.IsDigest(digest))
            {
                RejectFrame(server.NetworkManager, connection);
                return;
            }
            var reason = RegistryTransfer.Utf8.GetString(body.Slice(AckReasonOffset));
            var decision = pending.Ticket.Acknowledge(pending.Ticket.Token, digest, reason);
            if (decision == Acknowledgement.Ignored)
            {
                return;
            }
            _pending.Remove(connection);
            try
            {
                if (decision == Acknowledgement.Rejected)
                {
                    throw new InvalidDataException(new string(reason.Where(ch => !char.IsControl(ch)).ToArray()));
                }
                CompleteAuthentication(server, connection, new Connection(token));
            }
            catch (InvalidDataException error)
            {
                _game.Report($"Peer rejected the StellarWorks registry or networking protocol: {error.Message}");
                connection.Disconnect(false);
            }
        }

        private bool CompleteAuthentication(ServerManager server, NetworkConnection connection, Connection session)
        {
            _approved.Add(connection, session);
            _completing = connection;
            try
            {
                _authenticate.Invoke(server, new object[] { connection });
                return connection.IsActive && connection.IsAuthenticated;
            }
            catch (Exception error)
            {
                _approved.Remove(connection);
                connection.Disconnect(false);
                _game.Report($"Could not complete native peer authentication: {error}");
                return false;
            }
            finally
            {
                _completing = null;
            }
        }

        private sealed class Pending
        {
            internal Pending(double expires) => (Expires, Token) = (expires, Guid.ParseExact(Ticket.Token, "N"));
            internal AuthenticationTicket Ticket { get; } = new();
            internal Guid Token { get; }
            internal double Expires { get; }
            internal int Cursor, InvalidFrames;
            internal double Retry;
        }

        private sealed record Manifest(string Digest, byte[][] Chunks);

        private sealed record ClientSession(Guid Token, string? Digest, byte[]? Ack);
    }
}
