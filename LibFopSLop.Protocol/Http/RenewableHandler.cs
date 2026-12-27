namespace LibFopSLop.Protocol.Http;

/// <summary>
/// Lets all open connections be given up at once. After a change of network they are dead without knowing it, and a request that
/// gets one of them waits until its time is up.
/// </summary>
internal sealed class RenewableHandler(Func<HttpMessageHandler> create) : HttpMessageHandler
{
    private HttpMessageInvoker _current = new(create());
    private int _disposed;

    /// <summary>Requests that are under way fail; the next ones get new connections.</summary>
    public void Renew()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            Interlocked.Exchange(ref _current, new HttpMessageInvoker(create())).Dispose();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref _current);
        try
        {
            return await current.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException
            && cancellationToken.IsCancellationRequested == false && ReferenceEquals(current, Volatile.Read(ref _current)) == false)
        {
            // One that was under way may have reached the server; ConnectionError would let WebRetryHandler send a paid upload again
            var reason = error is ObjectDisposedException ? HttpRequestError.ConnectionError : HttpRequestError.ResponseEnded;
            throw new HttpRequestException(reason, "The connection was given up after a change of network.", error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _current.Dispose();
        }

        base.Dispose(disposing);
    }
}
