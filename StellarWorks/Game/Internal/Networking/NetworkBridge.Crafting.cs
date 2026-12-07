using System.Buffers.Binary;
using System.Text;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Industry;
using UnityEngine;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NetworkBridge
    {
        private const int SequenceBytes = sizeof(ulong);
        private const int BenchAddressBytes = sizeof(uint) + sizeof(ushort);
        private const int CraftRequestHeader = SequenceBytes + BenchAddressBytes + 16;
        private const int CraftResultLength = SequenceBytes + 1;
        private const int MaximumRecipeIdBytes = 129;
        private ulong _craftSequence;

        internal bool TrySendCraft(PartAddress address, Guid benchId, ContentId recipe, out ulong sequence)
        {
            sequence = 0;
            if (_network is not { IsClientStarted: true } network || _client is not { } session ||
                _game.World is not { Authority: false, View.State: WorldState.Loaded })
            {
                return false;
            }

            sequence = ++_craftSequence;
            var id = recipe.ToString();
            var body = new byte[CraftRequestHeader + id.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(body, sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(SequenceBytes), address.Ship);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(SequenceBytes + sizeof(uint)), address.Part);
            benchId.TryWriteBytes(body.AsSpan(SequenceBytes + BenchAddressBytes, 16));
            Encoding.ASCII.GetBytes(id.AsSpan(), body.AsSpan(CraftRequestHeader));
            network.ClientManager.Broadcast(new StellarWorksBroadcast(WireKind.CraftRequest, session.Token, body), Channel.Reliable);
            return true;
        }

        private void ReceiveCraftRequest(NetworkManager manager, NetworkConnection sender, Connection session, ReadOnlySpan<byte> body)
        {
            if (body.Length is <= CraftRequestHeader or > CraftRequestHeader + MaximumRecipeIdBytes)
            {
                RejectFrame(manager, sender);
                return;
            }
            var sequence = BinaryPrimitives.ReadUInt64LittleEndian(body);
            var address = new PartAddress(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(SequenceBytes)),
                BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(SequenceBytes + sizeof(uint))));
            var bench = new Guid(body.Slice(SequenceBytes + BenchAddressBytes, 16));
            if (sequence == 0 || bench == Guid.Empty)
            {
                RejectFrame(manager, sender);
                return;
            }
            if (sequence <= session.LastCraftRequest || !session.CraftBudget.Take(Time.unscaledTimeAsDouble, 32, 8192, body.Length))
            {
                return;
            }

            ContentId recipe;
            try
            {
                recipe = ContentId.Parse(Encoding.ASCII.GetString(body.Slice(CraftRequestHeader)));
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                RejectFrame(manager, sender);
                return;
            }

            session.LastCraftRequest = sequence;
            var result = _game.World is { Authority: true } world && MasterObserves(manager, sender) &&
                session.Observations.ContainsKey(address)
                ? world.TryCraft(sender.ClientId, address, bench, recipe)
                : InventoryFailure.Unavailable;
            var response = new byte[CraftResultLength];
            BinaryPrimitives.WriteUInt64LittleEndian(response, sequence);
            response[SequenceBytes] = (byte)result;
            manager.ServerManager.Broadcast(sender, new StellarWorksBroadcast(WireKind.CraftResult, session.Token, response),
                true, Channel.Reliable);
        }

        private void ReceiveCraftResult(NetworkManager manager, ReadOnlySpan<byte> body)
        {
            if (body.Length != CraftResultLength || body[SequenceBytes] > (byte)InventoryFailure.MutationFailed)
            {
                RejectFrame(manager, null);
                return;
            }
            _game.Crafting?.Complete(BinaryPrimitives.ReadUInt64LittleEndian(body), (InventoryFailure)body[SequenceBytes]);
        }
    }
}
