using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One AttachmentBlock row of an avatar appearance: the attached item and its attachment point.</summary>
    /// <summary>One AvatarAppearance attachment row; the id is the attachment object's region UUID.</summary>
    public readonly record struct SimAvatarAttachment(Guid ObjectId, byte AttachmentPoint)
    {
        /// <summary>Historical name for <see cref="ObjectId"/>; this is not an inventory item id.</summary>
        public Guid ItemId => ObjectId;
    }

    /// <summary>The agent's own appearance message: the simulator's record of the outfit and hover state.</summary>
    public readonly record struct SimSelfAppearance(int AppearanceVersion, int CofVersion, uint Flags, Vector3? HoverHeight, IReadOnlyList<SimAvatarAttachment> Attachments)
    {
        public ReadOnlyMemory<byte> TextureEntry { get; init; }

        public ReadOnlyMemory<byte> VisualParameters { get; init; }
    }

    public static partial class SimMessages
    {
        public static bool TryReadSelfAppearance(ReadOnlySpan<byte> body, Guid agent, out SimSelfAppearance appearance)
        {
            return TryReadAvatarAppearance(body, out var sender, out appearance) && sender == agent;
        }

        /// <summary>
        /// Reads AvatarAppearance for any avatar. AppearanceData is optional (older senders stop before it): the version
        /// resolves to 1 when absent or zero, as resolve_appearance_version does; versions above 1 are unsupported.
        /// Null attachment ids are discarded (llvoavatar.cpp:9747-9990).
        /// </summary>
        public static bool TryReadAvatarAppearance(ReadOnlySpan<byte> body, out Guid sender, out SimSelfAppearance appearance)
        {
            appearance = default;
            sender = Guid.Empty;
            const int SenderSize = GuidSize + 1;
            const int VisualParamRowSize = 1;
            const int AppearanceDataRowSize = 1 + sizeof(int) + sizeof(uint);
            const int HoverRowSize = 3 * sizeof(float);
            const int AttachmentRowSize = GuidSize + 1;
            if (body.Length < SenderSize)
            {
                return false;
            }

            sender = ReadGuid(body);
            body = body[SenderSize..];
            if (TryReadField(ref body, 0, 2, out var textures) == false || textures.IsEmpty)
            {
                return false;
            }

            // The viewer needs more than one visual parameter before it trusts the baked textures.
            if (TryTakeAppearanceBlock(ref body, VisualParamRowSize, out var parameters) == false || parameters.Length < 2)
            {
                return false;
            }

            var appearanceVersion = 1;
            var cofVersion = -1;
            var flags = 0u;
            if (TryTakeAppearanceBlock(ref body, AppearanceDataRowSize, out var appearanceData) == false)
            {
                return false;
            }

            if (appearanceData.IsEmpty == false)
            {
                if (appearanceData.Length < AppearanceDataRowSize)
                {
                    return false;
                }

                var versionField = appearanceData[0];
                cofVersion = BinaryPrimitives.ReadInt32LittleEndian(appearanceData[1..]);
                flags = BinaryPrimitives.ReadUInt32LittleEndian(appearanceData[(1 + sizeof(int))..]);
                if (versionField > 1)
                {
                    return false;
                }

                appearanceVersion = versionField == 0 ? 1 : versionField;
            }

            if (TryTakeAppearanceBlock(ref body, HoverRowSize, out var hover) == false)
            {
                return false;
            }

            Vector3? hoverHeight = hover.IsEmpty == false ? ReadVector(hover) : null;
            if (TryTakeAppearanceBlock(ref body, AttachmentRowSize, out var attachments) == false || body.IsEmpty == false)
            {
                return false;
            }

            var rows = new List<SimAvatarAttachment>(attachments.Length / AttachmentRowSize);
            for (var offset = 0; offset < attachments.Length; offset += AttachmentRowSize)
            {
                var objectId = ReadGuid(attachments[offset..]);
                if (objectId != Guid.Empty)
                {
                    rows.Add(new SimAvatarAttachment(objectId, attachments[offset + GuidSize]));
                }
            }

            appearance = new SimSelfAppearance(appearanceVersion, cofVersion, flags, hoverHeight, rows.AsReadOnly())
            {
                TextureEntry = textures.ToArray(),
                VisualParameters = parameters.ToArray(),
            };
            return true;
        }

        /// <summary>Variable blocks are a one-byte row count followed by fixed-size rows, not a byte length.</summary>
        private static bool TryTakeAppearanceBlock(ref ReadOnlySpan<byte> body, int rowSize, out ReadOnlySpan<byte> rows)
        {
            rows = default;
            if (body.IsEmpty == true)
            {
                return true;
            }

            var length = 1 + body[0] * rowSize;
            if (body.Length < length)
            {
                return false;
            }

            rows = body.Slice(1, length - 1);
            body = body[length..];
            return true;
        }
    }
}
