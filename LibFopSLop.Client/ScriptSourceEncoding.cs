using System.Text;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal static class ScriptSourceEncoding
    {
        public static byte[] Encode(string source)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (source.Contains('\0') == true)
            {
                throw new ArgumentException("Script source must not contain NUL characters.", nameof(source));
            }
            try
            {
                var encoding = new UTF8Encoding(false, true);
                var length = encoding.GetByteCount(source);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(length, GridHttp.MaximumScriptSourceBytes, nameof(source));
                return encoding.GetBytes(source);
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Script source must contain valid Unicode.", nameof(source));
            }
        }
    }
}
