using System.Net;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>
    /// The proxy of all web requests. It is one for the program because connections to the grid are shared between sessions, and
    /// it takes effect with the next request.
    /// </summary>
    public static class NetworkProxy
    {
        private static readonly Switch s_grid = new(null);
        private static readonly Switch s_web = new(HttpClient.DefaultProxy);

        /// <summary>For requests to the grid, which otherwise go directly.</summary>
        public static IWebProxy Grid => s_grid;

        /// <summary>For other requests, which otherwise go the way the system is set to.</summary>
        public static IWebProxy Web => s_web;

        /// <summary>Sends web requests through a SOCKS 5 proxy, or with null as before.</summary>
        public static void Use(SocksProxy? proxy)
        {
            s_grid.Set(proxy);
            s_web.Set(proxy);
        }

        private sealed class Switch(IWebProxy? otherwise) : IWebProxy
        {
            private volatile WebProxy? _proxy;

            public ICredentials? Credentials
            {
                get => (_proxy ?? otherwise)?.Credentials;
                set => throw new NotSupportedException();
            }

            public Uri? GetProxy(Uri destination) => (_proxy ?? otherwise)?.GetProxy(destination);

            public bool IsBypassed(Uri host) => (_proxy ?? otherwise)?.IsBypassed(host) ?? true;

            public void Set(SocksProxy? proxy)
            {
                _proxy = proxy is null
                    ? null
                    : new WebProxy(new UriBuilder("socks5", proxy.Host, proxy.Port).Uri)
                    {
                        Credentials = proxy.UserName.Length > 0 ? new NetworkCredential(proxy.UserName, proxy.Password) : null,
                    };
            }
        }
    }
}
