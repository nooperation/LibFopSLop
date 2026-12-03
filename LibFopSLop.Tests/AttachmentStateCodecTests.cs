using LibFopSLop.Client;

namespace LibFopSLop.Tests;

public sealed class AttachmentStateCodecTests
{
    [Theory]
    [InlineData(0x10, 0x01)]
    [InlineData(0x01, 0x10)]
    [InlineData(0x2A, 0xA2)]
    [InlineData(0x00, 0x00)]
    public void DecodePointSwapsTheStateNibbles(byte state, byte expected)
    {
        Assert.Equal(expected, AttachmentStateCodec.DecodePoint(state));
    }

    [Fact]
    public void ChestAttachmentUsesViewerPointNumberAfterDecoding()
    {
        // Attachment point 1 (Chest) is stored in the high nibble on the wire.
        var point = AttachmentStateCodec.Decode(0x10);

        Assert.Equal(AttachmentPoint.Chest, point);
        Assert.True(AttachmentStateCodec.IsAttachment(0x10));
        Assert.False(AttachmentStateCodec.IsAttachment(0x00));
    }
}
