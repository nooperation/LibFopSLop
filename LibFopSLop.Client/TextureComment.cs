using System.Globalization;
using System.Text;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Uploader metadata embedded in a Second Life JPEG2000 texture's COM marker. The marker's
    /// comment string contains URL-style key/value pairs; "a" is the uploader UUID and "z" is the
    /// upload timestamp in yyyyMMddHHmmss form.
    /// </summary>
    public sealed record TextureComment(Guid UploaderId, DateTimeOffset? UploadedAt)
    {
        public bool HasUploader => UploaderId != Guid.Empty;
        public bool HasUploadedAt => UploadedAt is not null;
    }

    public static class TextureCommentParser
    {
        private const byte Marker = 0xFF;
        private const byte CommentMarker = 0x64;
        private const int ScanLength = 1024;
        private const int MaximumCommentLength = 200;

        public static TextureComment? Parse(ReadOnlySpan<byte> texture)
        {
            if (texture.Length < 8)
            {
                return null;
            }

            var limit = Math.Min(texture.Length, ScanLength);
            for (var position = 0; position + 7 < limit; position++)
            {
                if (texture[position] != Marker || texture[position + 1] != CommentMarker)
                {
                    continue;
                }

                var length = (texture[position + 2] << 8) | texture[position + 3];
                if (length <= 4 || length > MaximumCommentLength)
                {
                    continue;
                }

                var commentLength = length - 4;
                var start = position + 6;
                var end = start + commentLength;
                if (end > texture.Length)
                {
                    continue;
                }

                if (end < texture.Length && texture[end] != Marker)
                {
                    continue;
                }

                var text = Encoding.Latin1.GetString(texture.Slice(start, commentLength)).TrimEnd('\0');
                var values = ParsePairs(text);
                var uploaderId = values.TryGetValue("a", out var uploaderText)
                    && Guid.TryParse(uploaderText, out var parsedUploader)
                    ? parsedUploader
                    : Guid.Empty;
                DateTimeOffset? uploadedAt = null;
                if (values.TryGetValue("z", out var dateText)
                    && DateTime.TryParseExact(
                        dateText,
                        "yyyyMMddHHmmss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var parsedDate))
                {
                    uploadedAt = new DateTimeOffset(parsedDate, TimeSpan.Zero);
                }

                if (uploaderId != Guid.Empty || uploadedAt is not null)
                {
                    return new TextureComment(uploaderId, uploadedAt);
                }
            }

            return null;
        }

        private static Dictionary<string, string> ParsePairs(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var position = 0;
            while (position < text.Length)
            {
                var equals = text.IndexOf('=', position);
                if (equals < 0)
                {
                    break;
                }

                var key = text[position..equals];
                var amp = text.IndexOf('&', equals + 1);
                var value = amp < 0 ? text[(equals + 1)..] : text[(equals + 1)..amp];
                if (key.Length > 0)
                {
                    values[key] = value;
                }

                if (amp < 0)
                {
                    break;
                }

                position = amp + 1;
            }

            return values;
        }
    }
}
