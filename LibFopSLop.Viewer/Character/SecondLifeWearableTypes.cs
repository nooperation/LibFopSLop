namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Static wearable-type tables from the official dictionaries: type names and asset classes
    /// (llwearabletype.cpp:35-55), the local texture slots each type owns and their default images
    /// (llavatarappearancedefines.cpp:42-78, llviewerwearable.cpp:301-312, settings.xml UIImgDefault*UUID).
    /// </summary>
    public static class SecondLifeWearableTypes
    {
        public const int Shape = 0;
        public const int Skin = 1;
        public const int Hair = 2;
        public const int Eyes = 3;
        public const int Gloves = 9;
        public const int Skirt = 12;
        public const int Alpha = 13;
        public const int Tattoo = 14;
        public const int Physics = 15;
        public const int Universal = 16;
        public const int Count = 17;

        /// <summary>IMG_DEFAULT_AVATAR (indra_constants.cpp:51), used where a slot has no named default.</summary>
        public static readonly Guid DefaultAvatarTexture = new("c228d1cf-4b5d-4ba8-84f4-899a0796aa97");

        private static readonly Guid DefaultClothingTexture = new("5748decc-f629-461c-9a36-a35a221fe21f");
        private static readonly Guid DefaultEyesTexture = new("6522e74d-1660-4e7f-b601-6f48c1659a77");
        private static readonly Guid DefaultHairTexture = new("7ca39b4c-bd19-4699-aff7-f93fd03d3e7b");

        private static readonly string[] Names =
        [
            "shape", "skin", "hair", "eyes", "shirt", "pants", "shoes", "socks", "jacket", "gloves",
            "undershirt", "underpants", "skirt", "alpha", "tattoo", "physics", "universal",
        ];

        private static readonly string[] NewNames =
        [
            "New Shape", "New Skin", "New Hair", "New Eyes", "New Shirt", "New Pants", "New Shoes", "New Socks",
            "New Jacket", "New Gloves", "New Undershirt", "New Underpants", "New Skirt", "New Alpha", "New Tattoo",
            "New Physics", "New Universal",
        ];

        // Local texture slot -> owning wearable type, -1 for baked and invalid slots (TEX_NUM_INDICES = 45).
        private static readonly sbyte[] TextureOwners = BuildTextureOwners();

        private static readonly int[][] TexturesByType = BuildTexturesByType();

        public static string Name(int type) => (uint)type < Count ? Names[type] : "invalid";

        public static string NewName(int type) => (uint)type < Count ? NewNames[type] : "Invalid Wearable";

        /// <summary>Body parts (shape, skin, hair, eyes) are asset type 13; everything else is clothing (5).</summary>
        public static bool IsBodyPart(int type) => type is >= Shape and <= Eyes;

        public static int TypeFromName(string name)
        {
            for (var index = 0; index < Names.Length; index++)
            {
                if (string.Equals(Names[index], name, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>The local texture slots a wearable of this type writes, in slot order.</summary>
        public static ReadOnlySpan<int> TextureSlots(int type) => (uint)type < Count ? TexturesByType[type] : [];

        public static int TextureOwner(int slot) => (uint)slot < TextureOwners.Length ? TextureOwners[slot] : -1;

        public static Guid DefaultTexture(int slot)
        {
            return slot switch
            {
                3 => DefaultEyesTexture,
                4 => DefaultHairTexture,
                1 or 2 or 7 or 12 or 13 or 14 or 15 or 16 or 17 or 18 or (>= 21 and <= 25) => DefaultClothingTexture,
                _ => DefaultAvatarTexture,
            };
        }

        private static sbyte[] BuildTextureOwners()
        {
            var owners = new sbyte[45];
            Array.Fill(owners, (sbyte)-1);
            owners[0] = owners[5] = owners[6] = Skin;
            owners[1] = 4;
            owners[2] = 5;
            owners[3] = Eyes;
            owners[4] = Hair;
            owners[7] = 6;
            owners[12] = 7;
            owners[13] = owners[14] = 8;
            owners[15] = Gloves;
            owners[16] = 10;
            owners[17] = 11;
            owners[18] = Skirt;
            for (var slot = 21; slot <= 25; slot++)
            {
                owners[slot] = Alpha;
            }

            for (var slot = 26; slot <= 28; slot++)
            {
                owners[slot] = Tattoo;
            }

            for (var slot = 29; slot <= 39; slot++)
            {
                owners[slot] = Universal;
            }

            return owners;
        }

        private static int[][] BuildTexturesByType()
        {
            var lists = new List<int>[Count];
            for (var type = 0; type < Count; type++)
            {
                lists[type] = [];
            }

            for (var slot = 0; slot < TextureOwners.Length; slot++)
            {
                if (TextureOwners[slot] >= 0)
                {
                    lists[TextureOwners[slot]].Add(slot);
                }
            }

            return lists.Select(list => list.ToArray()).ToArray();
        }
    }
}
