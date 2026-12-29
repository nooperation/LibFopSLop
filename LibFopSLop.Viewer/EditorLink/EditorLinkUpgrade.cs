using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>The HTTP request that opens a web socket (RFC 6455, 4.2).</summary>
    internal static class EditorLinkUpgrade
    {
        public const int MaximumLength = 8192;
        private const string KeySuffix = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        /// <summary>The answer, and whether the socket is open after it.</summary>
        public static (string Response, bool IsOpen) Answer(string request)
        {
            var lines = request.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length != 3 || first[0] != "GET" || first[2] != "HTTP/1.1")
            {
                return Refuse("400 Bad Request");
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                if (line.Length == 0)
                {
                    break;
                }

                var colon = line.IndexOf(':');
                if (colon <= 0 || headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()) == false)
                {
                    return Refuse("400 Bad Request");
                }
            }

            // Only web pages send an origin, and none has any business here
            if (headers.ContainsKey("Origin") || IsThisComputer(headers.GetValueOrDefault("Host")) == false)
            {
                return Refuse("403 Forbidden");
            }

            if (string.Equals(headers.GetValueOrDefault("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase) == false
                || headers.GetValueOrDefault("Connection")?.Contains("upgrade", StringComparison.OrdinalIgnoreCase) != true
                || headers.GetValueOrDefault("Sec-WebSocket-Version") != "13"
                || headers.GetValueOrDefault("Sec-WebSocket-Key") is not { Length: 24 } key)
            {
                return Refuse("400 Bad Request");
            }

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + KeySuffix)));
            return ($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n", true);
        }

        /// <summary>A name somebody else pointed at this computer is refused too.</summary>
        private static bool IsThisComputer(string? host)
        {
            if (host is null)
            {
                return false;
            }

            var end = host.StartsWith('[') ? host.IndexOf(']') + 1 : host.IndexOf(':');
            return (end > 0 ? host[..end] : host).ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]";
        }

        private static (string, bool) Refuse(string status) => ($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", false);
    }
}
