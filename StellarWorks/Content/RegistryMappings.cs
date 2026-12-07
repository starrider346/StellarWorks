using System.Globalization;
using Newtonsoft.Json.Linq;
using StellarWorks.API;

namespace StellarWorks.Content
{
    internal enum RegistryKind { Part = 1, Item = 2, Research = 3 }
    internal readonly record struct RegistryMapping(RegistryKind Kind, ContentId Id, uint Number);

    internal sealed class RegistryMappings
    {
        internal const int MaximumEntries = 8192;
        private readonly Dictionary<(RegistryKind Kind, ContentId Id), uint> _numbers = new();
        private readonly Dictionary<(RegistryKind Kind, uint Number), ContentId> _identities = new();

        internal RegistryMappings(IEnumerable<RegistryMapping> rows)
        {
            var sorted = rows.OrderBy(row => row.Kind).ThenBy(row => row.Id).ToArray();
            if (sorted.Length > MaximumEntries)
            {
                throw new InvalidDataException($"A world can bind at most {MaximumEntries} custom numeric IDs.");
            }
            foreach (var row in sorted)
            {
                if (!Valid(row) || !_numbers.TryAdd((row.Kind, row.Id), row.Number) ||
                    !_identities.TryAdd((row.Kind, row.Number), row.Id))
                {
                    throw new InvalidDataException($"Invalid or duplicate {row.Kind} mapping '{row.Id}' ({row.Number}).");
                }
            }
            Rows = Array.AsReadOnly(sorted);
        }

        internal IReadOnlyList<RegistryMapping> Rows { get; }

        internal uint Number(RegistryKind kind, ContentId id) =>
            TryNumber(kind, id, out var number) ? number : throw new InvalidDataException($"Missing {kind} mapping for '{id}'.");

        internal bool TryNumber(RegistryKind kind, ContentId id, out uint number) =>
            _numbers.TryGetValue((kind, id), out number) || (kind == RegistryKind.Item
                ? ContentRegistry.TryNativeItem(id, out number)
                : ContentRegistry.TryNative(id, Limit(kind), out number));

        internal ContentId Identity(RegistryKind kind, uint number) =>
            TryIdentity(kind, number, out var id) ? id :
                new ContentId("native", number.ToString(CultureInfo.InvariantCulture));

        internal bool TryIdentity(RegistryKind kind, uint number, out ContentId id) =>
            _identities.TryGetValue((kind, number), out id);

        internal static IEnumerable<RegistryMapping> Allocate(RegistryKind kind, IEnumerable<ContentId> installed,
            IEnumerable<uint> stock, IReadOnlyList<RegistryMapping> previous, bool fromServer)
        {
            var occupied = new HashSet<uint>(stock);
            var allocated = new HashSet<ContentId>();
            var definitions = new SortedSet<ContentId>(installed);
            var first = First(kind);
            foreach (var row in previous.Where(row => row.Kind == kind))
            {
                if (!Valid(row) || row.Number < first || !occupied.Add(row.Number) || !allocated.Add(row.Id))
                {
                    throw new InvalidDataException($"Native {kind} ID collision for '{row.Id}' ({row.Number}).");
                }
                if (!definitions.Contains(row.Id) && kind != RegistryKind.Part)
                {
                    throw new InvalidDataException($"World requires {kind} content '{row.Id}'. Verify its owning mod is installed.");
                }
                yield return row;
            }

            var next = (ulong)first;
            foreach (var id in definitions)
            {
                if (allocated.Contains(id))
                {
                    continue;
                }
                if (fromServer)
                {
                    throw new InvalidDataException($"The server has no {kind} mapping for '{id}'.");
                }
                while (next <= Limit(kind) && occupied.Contains((uint)next))
                {
                    next++;
                }
                if (next > Limit(kind))
                {
                    throw new InvalidDataException($"Native {kind} IDs are exhausted.");
                }
                yield return new RegistryMapping(kind, id, (uint)next++);
            }
        }

        internal static JArray WriteWire(IReadOnlyList<RegistryMapping> rows) =>
            new(rows.Select(row => new JArray((int)row.Kind, row.Id.ToString(), new JValue((long)row.Number))));

        internal static RegistryMappings ReadWire(JArray entries)
        {
            if (entries.Count > MaximumEntries)
            {
                throw new InvalidDataException("Too many native IDs in the registry manifest.");
            }
            var rows = new RegistryMapping[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i] is not JArray { Count: 3 } entry || entry[0].Type != JTokenType.Integer ||
                    entry[1].Type != JTokenType.String || entry[2].Type != JTokenType.Integer ||
                    !int.TryParse(entry[0].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var kind) ||
                    !uint.TryParse(entry[2].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    throw new InvalidDataException("Malformed native mapping in the registry manifest.");
                }
                rows[i] = new RegistryMapping((RegistryKind)kind, ContentId.Parse((string)entry[1]!), number);
            }
            return new RegistryMappings(rows);
        }

        internal static uint First(RegistryKind kind) => kind switch
        {
            RegistryKind.Item => 0x80000000,
            RegistryKind.Part or RegistryKind.Research => 10001,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        private static uint Limit(RegistryKind kind) => kind == RegistryKind.Item ? uint.MaxValue : ushort.MaxValue;
        private static bool Valid(RegistryMapping row) =>
            row.Kind is RegistryKind.Part or RegistryKind.Item or RegistryKind.Research &&
            row.Id.IsValid && row.Id.Owner != "native" && row.Number > 0 && row.Number <= Limit(row.Kind);
    }
}
