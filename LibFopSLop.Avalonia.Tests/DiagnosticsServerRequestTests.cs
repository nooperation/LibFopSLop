using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DiagnosticsServerRequestTests
{
    [Theory]
    [InlineData("127.0.0.1:18767", null, null, true)]
    [InlineData("localhost:18767", null, null, true)]
    [InlineData("[::1]:18767", null, null, true)]
    [InlineData(null, null, null, true)]
    [InlineData("127.0.0.1:18767", null, "none", true)]
    [InlineData("127.0.0.1:18767", "https://example.com", null, false)]
    [InlineData("127.0.0.1:18767", "null", null, false)]
    [InlineData("127.0.0.1:18767", null, "cross-site", false)]
    [InlineData("rebind.example.com:18767", null, null, false)]
    [InlineData("127.0.0.1.example.com", null, null, false)]
    [InlineData("127.0.0.1@example.com", null, null, false)]
    public void WebPagesAreRefused(string? host, string? origin, string? site, bool allowed)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (host is not null)
        {
            headers["host"] = host;
        }

        if (origin is not null)
        {
            headers["origin"] = origin;
        }

        if (site is not null)
        {
            headers["sec-fetch-site"] = site;
        }

        Assert.Equal(allowed, DiagnosticsServer.IsLocalToolRequest(headers));
    }
}
