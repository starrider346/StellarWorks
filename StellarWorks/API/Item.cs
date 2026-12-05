using System.Globalization;

namespace StellarWorks.API
{
    public static class Item
    {
        public static ContentId FromID(uint id)
        {
            if (id == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(id), "A native item number must be positive.");
            }
            return new ContentId("native", id.ToString(CultureInfo.InvariantCulture));
        }

        public static ContentId Registered(string modId, string itemId)
        {
            if (modId == "native")
            {
                throw new ArgumentException("Use Item.FromID for the native namespace.", nameof(modId));
            }
            return new ContentId(modId, itemId);
        }

        public static class Native
        {
            public static ContentId Aluminum { get; } = FromID(104);
            public static ContentId Biofuel { get; } = FromID(100);
            public static ContentId CarbonDioxide { get; } = FromID(107);
            public static ContentId Copper { get; } = FromID(112);
            public static ContentId Ethanol { get; } = FromID(111);
            public static ContentId Glass { get; } = FromID(102);
            public static ContentId Hydrogen { get; } = FromID(106);
            public static ContentId Ice { get; } = FromID(109);
            public static ContentId Iron { get; } = FromID(101);
            public static ContentId MiningLaser { get; } = FromID(2);
            public static ContentId Oxygen { get; } = FromID(108);
            public static ContentId PaintTool { get; } = FromID(3);
            public static ContentId RecyclerTool { get; } = FromID(1);
            public static ContentId StellarShard { get; } = FromID(103);
            public static ContentId Water { get; } = FromID(105);
            public static ContentId Wood { get; } = FromID(110);
        }
    }
}
