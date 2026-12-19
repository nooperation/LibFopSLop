namespace LibFopSLop.Protocol.Http
{
    /// <summary>One face's media settings from the viewer's LLMediaEntry LLSD schema.</summary>
    public sealed record ObjectMediaEntry
    {
        /// <summary>
        /// A face without media: the capability carries LLSD undefined for it, in both the GET answer and the UPDATE
        /// array (LLVOVolume::getMediaDataLLSD, llvovolume.cpp:126-144, leaves the element undefined when the TE has
        /// no media). Writing a default map instead would give that face media.
        /// </summary>
        public static ObjectMediaEntry None { get; } = new() { HasMedia = false };

        /// <summary>False for <see cref="None"/>: the face has no media entry.</summary>
        public bool HasMedia { get; init; } = true;

        public bool AltImageEnable { get; init; }
        public int Controls { get; init; }
        public string CurrentUrl { get; init; } = string.Empty;
        public string HomeUrl { get; init; } = string.Empty;
        public bool AutoLoop { get; init; }
        public bool AutoPlay { get; init; }
        public bool AutoScale { get; init; }
        public bool AutoZoom { get; init; }
        public bool FirstClickInteract { get; init; }
        public int WidthPixels { get; init; }
        public int HeightPixels { get; init; }
        public bool WhitelistEnable { get; init; }
        public IReadOnlyList<string> Whitelist { get; init; } = Array.Empty<string>();
        public int PermsInteract { get; init; }
        public int PermsControl { get; init; }

        public override string ToString()
        {
            return nameof(ObjectMediaEntry);
        }

        internal static ObjectMediaEntry Read(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            var whitelist = map.Entries.GetValueOrDefault("whitelist") is LlsdXml.Array entries
                ? entries.Items.OfType<LlsdXml.Scalar<string>>().Select(item => item.Data).ToArray()
                : [];
            return new ObjectMediaEntry
            {
                AltImageEnable = ReadBool(map, "alt_image_enable"),
                Controls = ReadInt(map, "controls") ?? 0,
                CurrentUrl = ReadText(map, "current_url") ?? string.Empty,
                HomeUrl = ReadText(map, "home_url") ?? string.Empty,
                AutoLoop = ReadBool(map, "auto_loop"),
                AutoPlay = ReadBool(map, "auto_play"),
                AutoScale = ReadBool(map, "auto_scale"),
                AutoZoom = ReadBool(map, "auto_zoom"),
                FirstClickInteract = ReadBool(map, "first_click_interact"),
                WidthPixels = ReadInt(map, "width_pixels") ?? 0,
                HeightPixels = ReadInt(map, "height_pixels") ?? 0,
                WhitelistEnable = ReadBool(map, "whitelist_enable"),
                Whitelist = Array.AsReadOnly(whitelist),
                PermsInteract = ReadInt(map, "perms_interact") ?? 0,
                PermsControl = ReadInt(map, "perms_control") ?? 0,
            };
        }

        internal LlsdXml.Value Write()
        {
            if (HasMedia == false)
            {
                return new LlsdXml.Undefined();
            }

            var entries = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["alt_image_enable"] = new LlsdXml.Scalar<bool>(AltImageEnable),
                ["controls"] = new LlsdXml.Scalar<int>(Controls),
                ["current_url"] = new LlsdXml.Scalar<string>(CurrentUrl),
                ["home_url"] = new LlsdXml.Scalar<string>(HomeUrl),
                ["auto_loop"] = new LlsdXml.Scalar<bool>(AutoLoop),
                ["auto_play"] = new LlsdXml.Scalar<bool>(AutoPlay),
                ["auto_scale"] = new LlsdXml.Scalar<bool>(AutoScale),
                ["auto_zoom"] = new LlsdXml.Scalar<bool>(AutoZoom),
                ["first_click_interact"] = new LlsdXml.Scalar<bool>(FirstClickInteract),
                ["width_pixels"] = new LlsdXml.Scalar<int>(WidthPixels),
                ["height_pixels"] = new LlsdXml.Scalar<int>(HeightPixels),
                ["whitelist_enable"] = new LlsdXml.Scalar<bool>(WhitelistEnable),
                ["whitelist"] = new LlsdXml.Array(Whitelist.Select(item => (LlsdXml.Value)new LlsdXml.Scalar<string>(item)).ToArray()),
                ["perms_interact"] = new LlsdXml.Scalar<int>(PermsInteract),
                ["perms_control"] = new LlsdXml.Scalar<int>(PermsControl),
            };
            return new LlsdXml.Map(entries);
        }

        private static bool ReadBool(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<bool> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data != 0,
                LlsdXml.Scalar<uint> value => value.Data != 0,
                _ => false,
            };
        }

        private static int? ReadInt(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } value => (int)value.Data,
                _ => null,
            };
        }

        private static string? ReadText(LlsdXml.Map map, string key)
        {
            return (map.Entries.GetValueOrDefault(key) as LlsdXml.Scalar<string>)?.Data;
        }
    }

    /// <summary>Whole-object media slice from the ObjectMedia capability, one entry per face.</summary>
    public sealed record ObjectMedia(Guid ObjectId, int Version, IReadOnlyList<ObjectMediaEntry> Faces)
    {
        public override string ToString()
        {
            return nameof(ObjectMedia);
        }
    }
}
