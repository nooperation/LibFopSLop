using System.Net;

namespace LibFopSLop.Protocol.Http;

/// <summary>When a web request that failed is sent again.</summary>
internal enum WebRetry
{
    /// <summary>The caller has its own rhythm.</summary>
    Never,

    /// <summary>Only when it never left this computer: it changes something, and twice could mean two folders or two fees.</summary>
    Unsent,

    /// <summary>After every passing trouble: it only asks, or it sets a value that is the same the second time.</summary>
    Always,
}

/// <summary>
/// Sends requests again after passing troubles, as the official viewer does for all of its requests: five times, after 1, 2, 4, 5
/// and 5 seconds or when the server says, for the statuses 499 to 599 and broken connections (HttpStatus::isRetryable,
/// httpcommon.cpp:232; HttpPolicy::retryOp, _httppolicy.cpp:153). It differs in one point: requests that change something are
/// sent again only when they never left. The caller's time limit counts for all tries together.
/// </summary>
internal sealed class WebRetryHandler(HttpMessageHandler inner, Func<TimeSpan, CancellationToken, Task>? delay = null) : DelegatingHandler(inner)
{
    private const int MaximumRetries = 5;
    private static readonly TimeSpan s_firstDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_longestServerDelay = TimeSpan.FromSeconds(30);
    private static readonly HttpRequestOptionsKey<WebRetry> s_key = new("LibFopSLop.WebRetry");

    // POST is used for asking too. These only read, or set a value that stays the same when it is set twice.
    private static readonly HashSet<string> s_repeatablePosts = new(StringComparer.Ordinal)
    {
        "AgentPreferences", "FetchInventory2", "FetchInventoryDescendents2", "FetchLib2", "FetchLibDescendents2", "GetMetadata", "GetObjectCost",
        "GetObjectPhysicsData", "GroupMemberData", "HomeLocation", "InterestList", "LandResources", "NavMeshGenerationStatus", "ParcelVoiceInfoRequest",
        "RemoteParcelRequest", "RenderMaterials", "ResourceCostSelected", "SearchStatRequest", "UpdateAgentInformation", "UpdateAgentLanguage",
    };

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private static long s_retries;
    private static long s_recovered;

    /// <summary>Requests that were sent again.</summary>
    public static long Retries => Interlocked.Read(ref s_retries);

    /// <summary>Requests that had an answer after all.</summary>
    public static long Recovered => Interlocked.Read(ref s_recovered);

    public static void Mark(HttpRequestMessage request, WebRetry retry) => request.Options.Set(s_key, retry);

    /// <summary>Marks a request to a capability. The chat history service wants its requests far apart, so it is left alone (llchatservicehistory.cpp:965).</summary>
    public static void Mark(HttpRequestMessage request, string capability)
    {
        if (capability.StartsWith("PersistentChat", StringComparison.Ordinal))
        {
            Mark(request, WebRetry.Never);
        }
        else if (request.Method == HttpMethod.Post && s_repeatablePosts.Contains(capability))
        {
            Mark(request, WebRetry.Always);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Options.TryGetValue(s_key, out var retry) == false)
        {
            retry = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head ? WebRetry.Always : WebRetry.Unsent;
        }

        var current = request;
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            TimeSpan? serverDelay = null;
            try
            {
                response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
                if (attempt >= MaximumRetries || retry != WebRetry.Always || IsPassing(response.StatusCode) == false)
                {
                    if (attempt > 0 && response.IsSuccessStatusCode)
                    {
                        Interlocked.Increment(ref s_recovered);
                    }

                    return response;
                }

                serverDelay = response.Headers.RetryAfter?.Delta;
            }
            catch (HttpRequestException error) when (attempt < MaximumRetries && MayRepeat(retry, error.HttpRequestError))
            {
            }

            response?.Dispose();
            Interlocked.Increment(ref s_retries);
            await _delay(DelayAfter(attempt, serverDelay), cancellationToken).ConfigureAwait(false);
            current = Copy(request);
        }
    }

    internal static TimeSpan DelayAfter(int attempt, TimeSpan? serverDelay)
    {
        if (serverDelay is { } wanted && wanted > TimeSpan.Zero && wanted < s_longestServerDelay)
        {
            return wanted;
        }

        var doubled = s_firstDelay * (1 << attempt);
        return doubled < s_longestDelay ? doubled : s_longestDelay;
    }

    private static bool IsPassing(HttpStatusCode status) => (int)status is >= 499 and <= 599;

    private static bool MayRepeat(WebRetry retry, HttpRequestError error) => error switch
    {
        // Nothing was sent
        HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.ProxyTunnelError => retry != WebRetry.Never,

        // A certificate or an answer that is wrong stays wrong
        HttpRequestError.SecureConnectionError or HttpRequestError.UserAuthenticationError or HttpRequestError.VersionNegotiationError
            or HttpRequestError.ConfigurationLimitExceeded or HttpRequestError.ExtendedConnectNotSupported => false,
        _ => retry == WebRetry.Always,
    };

    /// <summary>A message can be sent only once. The content is kept in memory by every caller, so it can be read again.</summary>
    private static HttpRequestMessage Copy(HttpRequestMessage request)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Content = request.Content,
            Version = request.Version,
            VersionPolicy = request.VersionPolicy,
        };
        foreach (var (name, values) in request.Headers.NonValidated)
        {
            copy.Headers.TryAddWithoutValidation(name, values);
        }

        foreach (var option in request.Options)
        {
            ((IDictionary<string, object?>)copy.Options)[option.Key] = option.Value;
        }

        return copy;
    }
}
