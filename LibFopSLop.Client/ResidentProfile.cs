using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    public sealed record ResidentProfileGroup(Guid Id, string Name, Guid? ImageId);

    public sealed record ResidentProfile(Guid AgentId)
    {
        public Guid? ImageId { get; init; }
        public Guid? FirstLifeImageId { get; init; }
        public Guid? PartnerId { get; init; }
        public string? About { get; init; }
        public string? FirstLifeAbout { get; init; }
        public DateTimeOffset? MemberSince { get; init; }
        public bool? HideAge { get; init; }
        public bool? Online { get; init; }
        public bool? AllowPublish { get; init; }
        public bool? Identified { get; init; }
        public bool? Transacted { get; init; }
        public string? CustomerType { get; init; }
        public string Notes { get; init; } = string.Empty;
        public int? CharterMember { get; init; }
        public string? Caption { get; init; }
        public IReadOnlyList<ResidentProfileGroup>? Groups { get; init; }

        internal static ResidentProfile Read(LlsdXml.Value value, Guid expectedId)
        {
            var map = InventoryAis.Map(value);
            if (InventoryAis.Id(map, "id") != expectedId)
            {
                throw InventoryAis.Invalid();
            }

            IReadOnlyList<ResidentProfileGroup>? groups = null;
            if (OptionalField(map, "groups") is { } groupValue)
            {
                if (groupValue is not LlsdXml.Array entries)
                {
                    throw InventoryAis.Invalid();
                }

                var results = new List<ResidentProfileGroup>();
                var ids = new HashSet<Guid>();
                foreach (var entry in entries.Items)
                {
                    var group = InventoryAis.Map(entry);
                    var id = InventoryAis.Id(group, "id");
                    if (ids.Add(id) == false)
                    {
                        throw InventoryAis.Invalid();
                    }

                    results.Add(new ResidentProfileGroup(id, OptionalText(group, "name") ?? throw InventoryAis.Invalid(), OptionalGuid(group, "image_id")));
                }

                groups = results.AsReadOnly();
            }

            return new ResidentProfile(expectedId)
            {
                ImageId = OptionalGuid(map, "sl_image_id"),
                FirstLifeImageId = OptionalGuid(map, "fl_image_id"),
                PartnerId = OptionalGuid(map, "partner_id"),
                About = OptionalText(map, "sl_about_text"),
                FirstLifeAbout = OptionalText(map, "fl_about_text"),
                MemberSince = OptionalField(map, "member_since") switch
                {
                    null => null,
                    LlsdXml.Scalar<DateTimeOffset> date => date.Data,
                    _ => throw InventoryAis.Invalid(),
                },
                HideAge = OptionalBoolean(map, "hide_age"),
                Online = OptionalBoolean(map, "online"),
                AllowPublish = OptionalBoolean(map, "allow_publish"),
                Identified = OptionalBoolean(map, "identified"),
                Transacted = OptionalBoolean(map, "transacted"),
                CustomerType = OptionalText(map, "customer_type"),
                // The viewer treats omitted notes as empty private notes, unlike withheld public fields.
                Notes = OptionalText(map, "notes") ?? string.Empty,
                CharterMember = OptionalField(map, "charter_member") switch
                {
                    null => null,
                    LlsdXml.Scalar<int> integer => integer.Data,
                    _ => throw InventoryAis.Invalid(),
                },
                Caption = OptionalText(map, "caption"),
                Groups = groups,
            };
        }

        private static LlsdXml.Value? OptionalField(LlsdXml.Map map, string key)
        {
            var value = InventoryAis.Field(map, key);
            return value is LlsdXml.Undefined ? null : value;
        }

        private static string? OptionalText(LlsdXml.Map map, string key)
        {
            return OptionalField(map, key) switch
            {
                null => null,
                LlsdXml.Scalar<string> text => text.Data,
                _ => throw InventoryAis.Invalid(),
            };
        }

        private static bool? OptionalBoolean(LlsdXml.Map map, string key)
        {
            return OptionalField(map, key) switch
            {
                null => null,
                LlsdXml.Scalar<bool> flag => flag.Data,
                _ => throw InventoryAis.Invalid(),
            };
        }

        private static Guid? OptionalGuid(LlsdXml.Map map, string key)
        {
            var id = OptionalField(map, key) switch
            {
                null => (Guid?)null,
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var uuid) == true => uuid,
                _ => throw InventoryAis.Invalid(),
            };
            return id == Guid.Empty ? null : id;
        }
    }
}
