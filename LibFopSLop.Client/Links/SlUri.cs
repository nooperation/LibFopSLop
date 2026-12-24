using System.Text;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The parts of a URI the official viewer reads from links (<c>LLURI</c>, llcommon/lluri.cpp:307-331, :345-400):
    /// scheme, authority, path and query, all still escaped. A fragment stays inside the path or query, as it does there.
    /// </summary>
    public sealed class SlUri
    {
        private SlUri(string scheme, string escapedAuthority, string escapedPath, string escapedQuery)
        {
            Scheme = scheme;
            EscapedAuthority = escapedAuthority;
            EscapedPath = escapedPath;
            EscapedQuery = escapedQuery;
        }

        /// <summary>The scheme as written, without the colon; empty when the text has no colon.</summary>
        public string Scheme { get; }

        public string EscapedAuthority { get; }

        public string EscapedPath { get; }

        public string EscapedQuery { get; }

        /// <summary>The unescaped host of the authority (<c>LLURI::hostName</c>, lluri.cpp:599-604).</summary>
        public string HostName
        {
            get
            {
                SplitAuthority(EscapedAuthority, out var host, out _);
                return Unescape(host);
            }
        }

        /// <summary>The port text of the authority, or empty.</summary>
        public string Port
        {
            get
            {
                SplitAuthority(EscapedAuthority, out _, out var port);
                return port;
            }
        }

        /// <summary>The unescaped query (<c>LLURI::query</c>, lluri.cpp:673-676).</summary>
        public string Query => Unescape(EscapedQuery);

        /// <summary>
        /// The path split on '/', empty parts dropped, each part still escaped (<c>LLURI::pathArray</c>,
        /// lluri.cpp:657-671).
        /// </summary>
        public IReadOnlyList<string> PathArray => SplitPath(EscapedPath);

        /// <summary>The query as unescaped key/value pairs (<c>LLURI::queryMap</c>, lluri.cpp:684-725).</summary>
        public IReadOnlyDictionary<string, string> QueryMap => ParseQueryMap(EscapedQuery);

        public static SlUri Parse(string escaped)
        {
            ArgumentNullException.ThrowIfNull(escaped);
            var colon = escaped.IndexOf(':');
            string scheme;
            string opaque;
            if (colon < 0)
            {
                scheme = string.Empty;
                opaque = escaped;
            }
            else
            {
                scheme = escaped[..colon];
                opaque = escaped[(colon + 1)..];
            }

            var authority = string.Empty;
            var path = string.Empty;
            if (IsHierarchical(scheme) == true && opaque.StartsWith("//", StringComparison.Ordinal) == true)
            {
                var slash = opaque.IndexOf('/', 2);
                var question = opaque.IndexOf('?', 2);
                if (slash < 0 && question < 0)
                {
                    authority = opaque[2..];
                }
                else if (question < 0)
                {
                    authority = opaque[2..slash];
                    path = opaque[slash..];
                }
                else if (slash < 0 || question < slash)
                {
                    authority = opaque[2..question];
                    path = opaque[question..];
                }
                else
                {
                    authority = opaque[2..slash];
                    path = opaque[slash..];
                }
            }

            var query = string.Empty;
            var queryStart = path.IndexOf('?');
            if (queryStart >= 0)
            {
                query = path[(queryStart + 1)..];
                path = path[..queryStart];
            }

            return new SlUri(scheme, authority, path, query);
        }

        public static IReadOnlyList<string> SplitPath(string escapedPath)
        {
            return escapedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        public static IReadOnlyDictionary<string, string> ParseQueryMap(string escapedQuery)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var tuple in escapedQuery.Split('&'))
            {
                if (tuple.Length == 0)
                {
                    continue;
                }

                var equals = tuple.IndexOf('=');
                if (equals >= 0)
                {
                    result[Unescape(tuple[..equals])] = Unescape(tuple[(equals + 1)..]);
                }
                else
                {
                    result[Unescape(tuple)] = string.Empty;
                }
            }

            return result;
        }

        /// <summary>
        /// Decodes %XX escapes as UTF-8 bytes; '+' stays a plus, and a malformed escape is kept as written
        /// (<c>LLURI::unescape</c>).
        /// </summary>
        public static string Unescape(string text)
        {
            if (string.IsNullOrEmpty(text) == true || text.Contains('%') == false)
            {
                return text ?? string.Empty;
            }

            var bytes = new List<byte>(text.Length);
            Span<byte> scratch = stackalloc byte[4];
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '%'
                    && index + 2 < text.Length
                    && Uri.IsHexDigit(text[index + 1]) == true
                    && Uri.IsHexDigit(text[index + 2]) == true)
                {
                    bytes.Add((byte)((Uri.FromHex(text[index + 1]) << 4) | Uri.FromHex(text[index + 2])));
                    index += 2;
                    continue;
                }

                if (char.IsHighSurrogate(character) == true && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) == true)
                {
                    var written = Encoding.UTF8.GetBytes(text.AsSpan(index, 2), scratch);
                    bytes.AddRange(scratch[..written].ToArray());
                    index++;
                    continue;
                }

                var count = Encoding.UTF8.GetBytes(text.AsSpan(index, 1), scratch);
                bytes.AddRange(scratch[..count].ToArray());
            }

            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        /// <summary>
        /// Percent-encodes every UTF-8 byte that is not in <paramref name="allowed"/>, upper-case hex
        /// (<c>LLURI::escape</c>).
        /// </summary>
        public static string Escape(string text, string allowed)
        {
            if (string.IsNullOrEmpty(text) == true)
            {
                return string.Empty;
            }

            var builder = new StringBuilder(text.Length);
            foreach (var value in Encoding.UTF8.GetBytes(text))
            {
                var character = (char)value;
                if (value < 0x80 && allowed.Contains(character) == true)
                {
                    builder.Append(character);
                }
                else
                {
                    builder.Append('%').Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        }

        private static bool IsHierarchical(string scheme)
        {
            return scheme is "http" or "https" or "ftp" or "secondlife" or "x-grid-location-info";
        }

        private static void SplitAuthority(string authority, out string host, out string port)
        {
            var hostPort = authority;
            var at = hostPort.LastIndexOf('@');
            if (at >= 0)
            {
                hostPort = hostPort[(at + 1)..];
            }

            port = string.Empty;
            if (hostPort.StartsWith('[') == true)
            {
                var close = hostPort.IndexOf(']');
                if (close > 0)
                {
                    if (close + 1 < hostPort.Length && hostPort[close + 1] == ':')
                    {
                        port = hostPort[(close + 2)..];
                    }

                    host = hostPort[..(close + 1)];
                    return;
                }
            }

            var colon = hostPort.LastIndexOf(':');
            if (colon >= 0)
            {
                port = hostPort[(colon + 1)..];
                hostPort = hostPort[..colon];
            }

            host = hostPort;
        }
    }
}
