namespace LibFopSLop.Protocol.Http
{
    /// <summary>Typed, read-only subset of the viewer ViewerBenefits capability document. Missing values stay unknown.</summary>
    public sealed record ViewerBenefits
    {
        public int? TextureUploadCost { get; init; }
        public int? SoundUploadCost { get; init; }
        public int? AnimationUploadCost { get; init; }
        public IReadOnlyList<int> LargeTextureUploadCosts { get; init; } = Array.Empty<int>();
        public int? AttachmentLimit { get; init; }
        public int? GroupMembershipLimit { get; init; }
        public int? PicksLimit { get; init; }
        public int? AnimatedObjectLimit { get; init; }
        public int? CreateGroupCost { get; init; }

        public override string ToString()
        {
            return nameof(ViewerBenefits);
        }

        internal static ViewerBenefits Read(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            var largeCosts = ReadCostList(map);
            var textureCost = ReadInt(map, "texture_upload_cost");
            if (largeCosts.Count == 0 && textureCost is { } baseCost)
            {
                largeCosts = Array.AsReadOnly(new[] { baseCost });
            }

            return new ViewerBenefits
            {
                TextureUploadCost = textureCost,
                SoundUploadCost = ReadInt(map, "sound_upload_cost"),
                AnimationUploadCost = ReadInt(map, "animation_upload_cost"),
                LargeTextureUploadCosts = largeCosts,
                AttachmentLimit = ReadInt(map, "attachment_limit"),
                GroupMembershipLimit = ReadInt(map, "group_membership_limit"),
                PicksLimit = ReadInt(map, "picks_limit"),
                AnimatedObjectLimit = ReadInt(map, "animated_object_limit"),
                CreateGroupCost = ReadInt(map, "create_group_cost"),
            };
        }

        private static IReadOnlyList<int> ReadCostList(LlsdXml.Map map)
        {
            if (map.Entries.GetValueOrDefault("large_texture_upload_cost") is not LlsdXml.Array array)
            {
                return Array.Empty<int>();
            }

            var costs = new List<int>();
            foreach (var item in array.Items)
            {
                if (item is LlsdXml.Scalar<int> { Data: >= 0 } cost)
                {
                    costs.Add(cost.Data);
                }
            }

            costs.Sort();
            return costs.AsReadOnly();
        }

        private static int? ReadInt(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } number => (int)number.Data,
                _ => null,
            };
        }
    }
}
