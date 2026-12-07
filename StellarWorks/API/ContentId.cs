namespace StellarWorks.API
{
    /// <summary>Identifies content by its namespace and local name.</summary>
    /// <remarks>Use the <c>owner:name</c> form when storing or exchanging an ID as text.</remarks>
    public readonly struct ContentId : IEquatable<ContentId>, IComparable<ContentId>
    {
        /// <summary>Creates a namespaced content identifier.</summary>
        /// <param name="owner">The content namespace.</param>
        /// <param name="name">The local name within that namespace.</param>
        /// <exception cref="ArgumentException">A segment is invalid. Each segment must contain 1–64 lowercase ASCII letters, digits, underscores, dots or hyphens, and must differ from <c>.</c> and <c>..</c>.</exception>
        public ContentId(string owner, string name)
        {
            Owner = Segment(owner, nameof(owner));
            Name = Segment(name, nameof(name));
        }

        /// <summary>Gets the namespace that owns the content.</summary>
        public string Owner { get; }
        /// <summary>Gets the local name within <see cref="Owner"/>.</summary>
        public string Name { get; }
        internal bool IsValid => Owner != null && Name != null;

        /// <summary>Parses a content identifier in <c>owner:name</c> form.</summary>
        /// <param name="value">The namespaced identifier.</param>
        /// <returns>The parsed identifier.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
        /// <exception cref="FormatException">The namespace or local name is missing.</exception>
        /// <exception cref="ArgumentException">Either segment has invalid characters or length.</exception>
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

        /// <summary>Compares IDs by namespace and then by local name, using ordinal comparisons.</summary>
        /// <param name="other">The ID to compare against.</param>
        /// <returns>A negative number, zero or a positive number according to the sort order.</returns>
        public int CompareTo(ContentId other)
        {
            var comparison = string.CompareOrdinal(Owner, other.Owner);
            return comparison != 0 ? comparison : string.CompareOrdinal(Name, other.Name);
        }

        /// <summary>Tests whether two IDs have identical namespaces and local names.</summary>
        /// <param name="other">The ID to compare against.</param>
        /// <returns><see langword="true"/> when both segments match.</returns>
        public bool Equals(ContentId other) => Owner == other.Owner && Name == other.Name;
        /// <summary>Tests whether an object is an equivalent content ID.</summary>
        /// <param name="obj">The object to compare against.</param>
        /// <returns><see langword="true"/> when the object is a content ID with matching segments.</returns>
        public override bool Equals(object? obj) => obj is ContentId other && Equals(other);
        /// <summary>Gets a hash code from the namespace and local name.</summary>
        /// <returns>The hash code for this identifier.</returns>
        public override int GetHashCode() => HashCode.Combine(Owner, Name);
        /// <summary>Formats the identifier as <c>owner:name</c>.</summary>
        /// <returns>The namespaced identifier as text.</returns>
        public override string ToString() => $"{Owner}:{Name}";
        /// <summary>Tests whether two content IDs are equal.</summary>
        /// <param name="left">The first ID.</param>
        /// <param name="right">The second ID.</param>
        /// <returns><see langword="true"/> when both segments match.</returns>
        public static bool operator ==(ContentId left, ContentId right) => left.Equals(right);
        /// <summary>Tests whether two content IDs differ.</summary>
        /// <param name="left">The first ID.</param>
        /// <param name="right">The second ID.</param>
        /// <returns><see langword="true"/> when either segment differs.</returns>
        public static bool operator !=(ContentId left, ContentId right) => !left.Equals(right);
    }
}
