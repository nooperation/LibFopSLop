using System.Text;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TextureCommentTests
{
    [Fact]
    public void ComMarkerCarriesUploaderAndDate()
    {
        var uploader = Guid.NewGuid();
        var texture = BuildTexture($"a={uploader:D}&z=20261204153000");

        var comment = TextureCommentParser.Parse(texture);

        Assert.NotNull(comment);
        Assert.Equal(uploader, comment.UploaderId);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 15, 30, 0, TimeSpan.Zero), comment.UploadedAt);
    }

    [Fact]
    public void ComMarkerWithoutUploaderMetadataIsIgnored()
    {
        var texture = BuildTexture("render pass 1");

        Assert.Null(TextureCommentParser.Parse(texture));
    }

    [Fact]
    public void MissingComMarkerReturnsNull()
    {
        var texture = new byte[128];
        texture[0] = 0xFF;
        texture[1] = 0x4F;

        Assert.Null(TextureCommentParser.Parse(texture));
    }

    private static byte[] BuildTexture(string commentText)
    {
        var comment = Encoding.ASCII.GetBytes(commentText);
        var length = comment.Length + 4;
        var texture = new byte[16 + comment.Length + 1];
        texture[0] = 0xFF;
        texture[1] = 0x4F;
        texture[10] = 0xFF;
        texture[11] = 0x64;
        texture[12] = (byte)(length >> 8);
        texture[13] = (byte)(length & 0xFF);
        texture[14] = 0;
        texture[15] = 1;
        comment.CopyTo(texture, 16);
        texture[^1] = 0xFF;
        return texture;
    }
}
