using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Utility;
using FishNet.Serializing;
using FishNet.Transporting;

namespace StellarWorks.Game.Internal
{
    internal enum WireKind : byte
    {
        Manifest = 1, ManifestAck, PartObservation, PartState, ObservationsRevoked = 6, CraftRequest, CraftResult
    }

    internal readonly record struct StellarWorksBroadcast(WireKind Kind, Guid Token, ReadOnlyMemory<byte> Body) : IBroadcast;

    internal static class NetworkWire
    {
        internal const int MaximumPartStateBytes = 16 * 1024;
        internal const int MaximumChunkBytes = 4096;
        internal const int MaximumReasonBytes = 256;
        private const int MaximumFrameBytes = MaximumPartStateBytes + 96;
        private const int HeaderBytes = 17;
        private static ushort _key;

        internal static void Describe(PatchPlan plan)
        {
            var readKey = PatchTargets.Method(typeof(Reader), "ReadUInt16", typeof(ushort));
            var length = PatchTargets.Method(typeof(Packets), "GetPacketLength", typeof(int), typeof(ushort), typeof(PooledReader), typeof(Channel));
            var readLength = PatchTargets.Method(typeof(Reader), "ReadInt32", typeof(int));
            var readSigned = PatchTargets.Method(typeof(Reader), "ReadSignedPackedWhole", typeof(long));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(readLength), readSigned);
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(length), readLength);

            var server = PatchTargets.Method(typeof(ServerManager), "ParseBroadcast", typeof(void),
                typeof(PooledReader), typeof(NetworkConnection), typeof(Channel));
            var client = PatchTargets.Method(typeof(ClientManager), "ParseBroadcast", typeof(void), typeof(PooledReader), typeof(Channel));
            foreach (var target in new[] { server, client })
            {
                var code = PatchTargets.OriginalCode(target);
                if (PatchTargets.UniqueCall(code, readKey) >= PatchTargets.UniqueCall(code, length))
                {
                    throw new InvalidOperationException($"Native broadcast header order changed in {target}.");
                }
            }
            plan.Add(server, typeof(NetworkWire), prefix: nameof(Server));
            plan.Add(client, typeof(NetworkWire), prefix: nameof(Client));
        }

        internal static void RegisterWriter()
        {
            var extensions = typeof(Reader).Assembly.GetType("FishNet.Broadcast.Helping.BroadcastExtensions", throwOnError: true)!;
            var key = PatchTargets.Method(extensions, "GetKey", typeof(ushort));
            _key = (ushort)key.MakeGenericMethod(typeof(StellarWorksBroadcast)).Invoke(null, null)!;
            GenericWriter<StellarWorksBroadcast>.SetWrite(Write);
        }

        private static void Write(Writer writer, StellarWorksBroadcast frame)
        {
            writer.WriteUInt8Unpacked((byte)frame.Kind);
            writer.WriteGuid(frame.Token);
            WriteBytes(writer, frame.Body);
        }

        private static void WriteBytes(Writer writer, ReadOnlyMemory<byte> bytes)
        {
            if (bytes.IsEmpty)
            {
                return;
            }
            if (!MemoryMarshal.TryGetArray(bytes, out var segment))
            {
                throw new InvalidOperationException("The network send payload needs array-backed storage.");
            }
            writer.WriteArraySegment(segment);
        }

        private static bool Server(ServerManager __instance, PooledReader __0, NetworkConnection __1, Channel __2) =>
            Consume(__instance.NetworkManager, __0, __2, __1);

        private static bool Client(ClientManager __instance, PooledReader __0, Channel __1) =>
            Consume(__instance.NetworkManager, __0, __1, null);

        private static bool Consume(FishNet.Managing.NetworkManager manager, PooledReader reader,
            Channel channel, NetworkConnection? connection)
        {
            var data = reader.GetRemainingData();
            var bytes = data.AsSpan();
            if (bytes.Length < 2 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != _key)
            {
                return true;
            }

            var bridge = GameBootstrap.Current?.Network;
            if (!TryLength(bytes.Slice(2), out var used, out var length) || length > bytes.Length - 2 - used)
            {
                reader.Skip(bytes.Length);
                bridge?.RejectFrame(manager, connection);
                return false;
            }

            reader.Skip(2 + used + length);
            if (length is < HeaderBytes or > MaximumFrameBytes)
            {
                bridge?.RejectFrame(manager, connection);
                return false;
            }

            var start = data.Offset + 2 + used;
            var wire = new ReadOnlyMemory<byte>(data.Array!, start, length);
            var kind = (WireKind)wire.Span[0];
            var token = new Guid(wire.Span.Slice(1, 16));
            if (token == Guid.Empty || kind is < WireKind.Manifest or > WireKind.CraftResult || (byte)kind == 5)
            {
                bridge?.RejectFrame(manager, connection);
            }
            else
            {
                bridge?.Receive(manager, kind, token, wire.Slice(HeaderBytes), channel, connection);
            }
            return false;
        }

        private static bool TryLength(ReadOnlySpan<byte> source, out int used, out int length)
        {
            uint raw = 0;
            used = 0;
            length = 0;
            for (var index = 0; index < source.Length && index < 5; index++)
            {
                var next = source[index];
                if (index == 4 && next > 15)
                {
                    return false;
                }
                raw |= (uint)(next & 127) << (index * 7);
                if ((next & 128) != 0)
                {
                    continue;
                }
                if ((raw & 1) != 0 || index != 0 && next == 0)
                {
                    return false;
                }
                used = index + 1;
                length = (int)(raw >> 1);
                return true;
            }
            return false;
        }

    }
}
