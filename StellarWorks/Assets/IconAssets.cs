using System.Buffers.Binary;
using StellarWorks.Networking;

namespace StellarWorks.Assets
{
    internal sealed record IconAsset(AssetReference Reference, byte[] Bytes, string Digest);

    internal sealed class IconAssets
    {
        private readonly AssetPaths _paths;
        private readonly Dictionary<AssetReference, IconAsset> _assets = new();

        internal IconAssets(AssetPaths paths) => _paths = paths;

        internal IconAsset? Load(AssetReference? reference)
        {
            if (reference == null)
            {
                return null;
            }
            if (_assets.TryGetValue(reference, out var icon))
            {
                return icon;
            }
            if (!string.Equals(Path.GetExtension(reference.Path), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Icon '{reference}' must be a PNG.");
            }
            var bytes = _paths.Read(reference, 1024 * 1024);
            if (bytes.Length < 45 || BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0A ||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8)) != 13 ||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) != 0x49484452 ||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)) is 0 or > 512 ||
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)) is 0 or > 512)
            {
                throw new InvalidDataException($"Icon '{reference}' has an invalid PNG header or exceeds 512 × 512 pixels.");
            }

            icon = new IconAsset(reference, bytes, RegistryTransfer.Digest(bytes));
            _assets.Add(reference, icon);
            return icon;
        }
    }
}
