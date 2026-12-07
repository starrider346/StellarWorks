using System.Globalization;

namespace StellarWorks.API
{
    /// <summary>Provides identifiers for native and mod-registered items.</summary>
    public static class Item
    {
        /// <summary>Creates an identifier for a native item number.</summary>
        /// <param name="id">The game's numeric item ID.</param>
        /// <returns>The item number in the <c>native</c> namespace.</returns>
        public static ContentId FromID(uint id) => new("native", id.ToString(CultureInfo.InvariantCulture));

        /// <summary>Creates a reference to an item in a mod namespace.</summary>
        /// <param name="modId">The namespace that owns the item.</param>
        /// <param name="itemId">The item's local identifier.</param>
        /// <returns>The namespaced item ID.</returns>
        /// <exception cref="ArgumentException">The namespace is <c>native</c> or either segment is invalid.</exception>
        public static ContentId Registered(string modId, string itemId)
        {
            if (modId == "native")
            {
                throw new ArgumentException("Use Item.FromID for the native namespace.", nameof(modId));
            }
            return new ContentId(modId, itemId);
        }

        /// <summary>Contains identifiers for commonly used native items.</summary>
        public static class Native
        {
            /// <summary>Gets the native aluminum item ID.</summary>
            public static ContentId Aluminum { get; } = FromID(104);
            /// <summary>Gets the native biofuel item ID.</summary>
            public static ContentId Biofuel { get; } = FromID(100);
            /// <summary>Gets the native build tool item ID.</summary>
            public static ContentId BuildTool { get; } = FromID(0);
            /// <summary>Gets the native carbon dioxide item ID.</summary>
            public static ContentId CarbonDioxide { get; } = FromID(107);
            /// <summary>Gets the native copper item ID.</summary>
            public static ContentId Copper { get; } = FromID(112);
            /// <summary>Gets the native ethanol item ID.</summary>
            public static ContentId Ethanol { get; } = FromID(111);
            /// <summary>Gets the native glass item ID.</summary>
            public static ContentId Glass { get; } = FromID(102);
            /// <summary>Gets the native hydrogen item ID.</summary>
            public static ContentId Hydrogen { get; } = FromID(106);
            /// <summary>Gets the native ice item ID.</summary>
            public static ContentId Ice { get; } = FromID(109);
            /// <summary>Gets the native iron item ID.</summary>
            public static ContentId Iron { get; } = FromID(101);
            /// <summary>Gets the native mining laser item ID.</summary>
            public static ContentId MiningLaser { get; } = FromID(2);
            /// <summary>Gets the native oxygen item ID.</summary>
            public static ContentId Oxygen { get; } = FromID(108);
            /// <summary>Gets the native paint tool item ID.</summary>
            public static ContentId PaintTool { get; } = FromID(3);
            /// <summary>Gets the native recycler tool item ID.</summary>
            public static ContentId RecyclerTool { get; } = FromID(1);
            /// <summary>Gets the native Stellar Shard item ID.</summary>
            public static ContentId StellarShard { get; } = FromID(103);
            /// <summary>Gets the native water item ID.</summary>
            public static ContentId Water { get; } = FromID(105);
            /// <summary>Gets the native wood item ID.</summary>
            public static ContentId Wood { get; } = FromID(110);
        }
    }
}
