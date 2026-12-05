using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using StellarWorks.Content;
using StellarWorks.Core;

namespace StellarWorks.Networking
{
    internal static class RegistryTransfer
    {
        internal const int Protocol = 8;
        internal static readonly UTF8Encoding Utf8 = new(false, true);
        internal const int MaximumBytes = 4 * 1024 * 1024;

        internal static bool IsDigest(string digest) => digest.Length == 64 &&
            digest.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');

        internal static (Guid World, string Content, RegistryMappings Mappings) ReadManifest(byte[] payload)
        {
            var document = JsonData.ParseObject(Utf8.GetString(payload));
            if (document["protocol"]?.Type != JTokenType.Integer || (int?)document["protocol"] != Protocol)
            {
                throw new InvalidDataException($"Server requires an incompatible StellarWorks handshake. This installation uses protocol {Protocol}.");
            }
            if (document["world"]?.Type != JTokenType.String ||
                !Guid.TryParseExact((string?)document["world"], "N", out var world) || world == Guid.Empty ||
                document["content"]?.Type != JTokenType.String || (string?)document["content"] is not { } content ||
                !IsDigest(content) || document["mappings"] is not JArray mappings)
            {
                throw new InvalidDataException("Invalid StellarWorks registry manifest.");
            }
            return (world, content, RegistryMappings.ReadWire(mappings));
        }

        internal static string Digest(byte[] data)
        {
            using (var hash = SHA256.Create())
            {
                return BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "");
            }
        }

        internal static byte[][] Split(byte[] data, int size)
        {
            if (data.Length == 0 || data.Length > MaximumBytes || size < 128)
            {
                throw new InvalidDataException("Registry transfer size is invalid.");
            }

            var chunks = new byte[(data.Length + size - 1) / size][];
            for (var index = 0; index < chunks.Length; index++)
            {
                var offset = index * size;
                var chunk = new byte[Math.Min(size, data.Length - offset)];
                Buffer.BlockCopy(data, offset, chunk, 0, chunk.Length);
                chunks[index] = chunk;
            }
            return chunks;
        }

        internal sealed class Receiver
        {
            private string? _token, _digest;
            private byte[][]? _chunks;
            private int _bytes, _received;

            internal byte[]? Add(string token, string digest, int index, int count, byte[] data)
            {
                if (token == null || token.Length != 32 || digest == null || digest.Length != 64 || count < 1 ||
                    count > 32768 || index < 0 || index >= count || data == null || data.Length < 1 ||
                    data.Length > 8192)
                {
                    throw new InvalidDataException("Invalid registry chunk.");
                }

                if (_token == null)
                {
                    _token = token;
                    _digest = digest;
                    _chunks = new byte[count][];
                }

                if (_token != token || _digest != digest || _chunks!.Length != count)
                {
                    throw new InvalidDataException("Registry transfer changed during handshake.");
                }

                if (_chunks[index] != null)
                {
                    if (!_chunks[index].SequenceEqual(data))
                    {
                        throw new InvalidDataException("Conflicting registry chunk.");
                    }

                    return null;
                }

                _bytes += data.Length;
                if (_bytes > MaximumBytes)
                {
                    throw new InvalidDataException("Registry exceeds transfer size limit.");
                }

                _chunks[index] = data;
                if (++_received != count)
                {
                    return null;
                }

                var bytes = _chunks.SelectMany(c => c).ToArray();
                if (Digest(bytes) != digest)
                {
                    throw new InvalidDataException("Registry checksum mismatch.");
                }

                return bytes;
            }
        }
    }
}
