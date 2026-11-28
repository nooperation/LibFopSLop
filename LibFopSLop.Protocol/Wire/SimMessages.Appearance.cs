using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One AttachmentBlock row of an avatar appearance: the attached item and its attachment point.</summary>
    public readonly record struct SimAvatarAttachment(Guid ItemId, byte AttachmentPoint);

    /// <summary>The agent's own appearance message: the simulator's record of the outfit and hover state.</summary>
    public readonly record struct SimSelfAppearance(int AppearanceVersion, int CofVersion, uint Flags,
        Vector3? HoverHeight, IReadOnlyList<SimAvatarAttachment> Attachments);

    public static partial class SimMessages
    {
        public static bool TryReadSelfAppearance(ReadOnlySpan<byte> body, Guid agent, out SimSelfAppearance appearance)
        {
            appearance = default;
            const int SenderSize = GuidSize + 1;
            const int VisualParamRowSize = 1;
            const int AppearanceDataRowSize = 1 + sizeof(int) + sizeof(uint);
            const int HoverRowSize = 3 * sizeof(float);
            const int AttachmentRowSize = GuidSize + 1;
            if (body.Length < SenderSize || ReadGuid(body) != agent)
            {
                return false;
            }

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

            if (TryTakeAppearanceBlock(ref body, AppearanceDataRowSize, out var appearanceData) == false
                || appearanceData.Length < AppearanceDataRowSize)
            {
                return false;
            }

            var appearanceVersion = appearanceData[0];
            var cofVersion = BinaryPrimitives.ReadInt32LittleEndian(appearanceData[1..]);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(appearanceData[(1 + sizeof(int))..]);

            // Version 1 is the only form the current viewer accepts.
            if (appearanceVersion != 1 || cofVersion < 0)
            {
                return false;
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
                rows.Add(new SimAvatarAttachment(ReadGuid(attachments[offset..]), attachments[offset + GuidSize]));
            }

            appearance = new SimSelfAppearance(appearanceVersion, cofVersion, flags, hoverHeight, rows.AsReadOnly());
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