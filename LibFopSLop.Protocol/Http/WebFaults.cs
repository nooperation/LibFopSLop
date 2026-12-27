using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Protocol.Http;

/// <summary>
/// Pretends that a part of this client's web requests fails, for diagnostics: by turns with "503 Service Unavailable" and with a
/// broken connection. A request that fails here is never sent, so nothing happens twice. Signing in is left alone.
/// </summary>
public static class WebFaults
{
    private static readonly ConcurrentDictionary<string, (int Requests, int Failed)> s_counts = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> s_names = new(StringComparer.Ordinal);
    private static int s_percent = int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_WEB_FAULT_PERCENT"), out var percent) ? Math.Clamp(percent, 0, 100) : 0;
    private static int s_failures;

    public static int Percent
    {
        get => Volatile.Read(ref s_percent);
        set => Volatile.Write(ref s_percent, Math.Clamp(value, 0, 100));
    }

    /// <summary>Only requests to this capability fail; null for all.</summary>
    public static string? Only { get; set; }

    /// <summary>The capabilities asked since the first fault was wanted, with the number of requests and of those that failed. No addresses: they are secrets.</summary>
    public static IReadOnlyList<(string Name, int Requests, int Failed)> Counts =>
        [.. s_counts.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => (entry.Key, entry.Value.Requests, entry.Value.Failed))];

    /// <summary>Requests that were sent again after a passing trouble, pretended or real, and those that had an answer after all.</summary>
    public static (long Retries, long Recovered) Repeated => (WebRetryHandler.Retries, WebRetryHandler.Recovered);

    public static void ResetCounts() => s_counts.Clear();

    /// <summary>Remembers which capability an address belongs to. Does nothing while no faults are wanted.</summary>
    internal static void Learn(IReadOnlyDictionary<string, Uri> grants)
    {
        if (Percent == 0)
        {
            return;
        }

        foreach (var (name, address) in grants)
        {
            s_names.TryAdd(KeyOf(address), name);
        }
    }

    /// <summary>The failure for this request, or null when it is to be sent.</summary>
    internal static Exception? Pick(Uri? address, out bool isUnavailable)
    {
        isUnavailable = false;
        var percent = Percent;
        if (percent == 0 || address is null || address.Host.StartsWith("login.", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = s_names.TryGetValue(KeyOf(address), out var known) ? known : "Other";
        var fails = (Only is not { Length: > 0 } only || only == name) && Random.Shared.Next(100) < percent;
        s_counts.AddOrUpdate(name, (1, fails ? 1 : 0), (_, count) => (count.Requests + 1, count.Failed + (fails ? 1 : 0)));
        if (fails == false)
        {
            return null;
        }

        isUnavailable = Interlocked.Increment(ref s_failures) % 2 == 0;
        return new HttpRequestException(HttpRequestError.ConnectionError, "The connection was broken on purpose.", new SocketException((int)SocketError.ConnectionReset));
    }

    /// <summary>Host and the first two parts of the path: a capability is "/cap/id", and what follows is the request.</summary>
    private static string KeyOf(Uri address)
    {
        var parts = address.AbsolutePath.Split('/', 4, StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', parts.Take(2).Prepend(address.Authority));
    }
}

/// <summary>Fails web requests during a <see cref="NetworkOutage"/> and as <see cref="WebFaults"/> says.</summary>
internal sealed class NetworkOutageHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (NetworkOutage.IsActive)
        {
            throw new HttpRequestException(
                HttpRequestError.ConnectionError, "The network is unreachable.", new SocketException((int)SocketError.NetworkUnreachable));
        }

        if (await LoginFaults.AnswerAsync(request, cancellationToken).ConfigureAwait(false) is { } pretended)
        {
            return pretended;
        }

        if (WebFaults.Pick(request.RequestUri, out var isUnavailable) is { } fault)
        {
            return isUnavailable
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request, Content = new ByteArrayContent([]) }
                : throw fault;
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
