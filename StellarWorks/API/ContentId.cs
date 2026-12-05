namespace StellarWorks.API
{
    public readonly struct ContentId : IEquatable<ContentId>, IComparable<ContentId>
    {
        public ContentId(string owner, string name)
        {
            Owner = Segment(owner, nameof(owner));
            Name = Segment(name, nameof(name));
        }

        public string Owner { get; }
        public string Name { get; }
        internal bool IsValid => Owner != null && Name != null;

        public static ContentId Parse(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }
            var split = value.IndexOf(':');
            if (split <= 0 || split == value.Length - 1)
            {
                throw new FormatException($"Expected a namespaced identifier, received '{value}'.");
            }
            return new ContentId(value.Substring(0, split), value.Substring(split + 1));
        }

        internal static ContentId Qualify(string owner, string id) =>
            id.IndexOf(':') < 0 ? new ContentId(owner, id) : Parse(id);

        internal static string Segment(string value, string parameter)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64 ||
                value == "." || value == ".." || value.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.')))
            {
                throw new ArgumentException("Use 1–64 lowercase ASCII letters, digits, underscores, dots or hyphens.", parameter);
            }

            return value;
        }

        public int CompareTo(ContentId other)
        {
            var comparison = string.CompareOrdinal(Owner, other.Owner);
            return comparison != 0 ? comparison : string.CompareOrdinal(Name, other.Name);
        }

        public bool Equals(ContentId other) => Owner == other.Owner && Name == other.Name;
        public override bool Equals(object? obj) => obj is ContentId other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Owner, Name);
        public override string ToString() => $"{Owner}:{Name}";
        public static bool operator ==(ContentId left, ContentId right) => left.Equals(right);
        public static bool operator !=(ContentId left, ContentId right) => !left.Equals(right);
    }
}
