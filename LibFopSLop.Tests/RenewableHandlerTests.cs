using System.Net;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests;

public sealed class RenewableHandlerTests
{
    [Fact]
    public async Task WhatWaitsOnADeadConnectionFailsAndTheNextRequestGetsANewOne()
    {
        var token = TestContext.Current.CancellationToken;
        var made = 0;
        using var handler = new RenewableHandler(() => new Connection(++made == 1));
        using var client = new HttpClient(handler, disposeHandler: false);
        var waiting = client.GetAsync("https://example.invalid/", token);
        Assert.False(waiting.IsCompleted);

        handler.Renew();

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => waiting);
        // It may have been sent, so a request that changes something must not be repeated
        Assert.Equal(HttpRequestError.ResponseEnded, failure.HttpRequestError);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("https://example.invalid/", token)).StatusCode);
        Assert.Equal(2, made);
    }

    /// <summary>One that is dead answers nothing until it is given up, as SocketsHttpHandler cancels what is under way.</summary>
    private sealed class Connection(bool isDead) : HttpMessageHandler
    {
        private readonly TaskCompletionSource<HttpResponseMessage> _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            isDead ? _never.Task : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        protected override void Dispose(bool disposing) => _never.TrySetCanceled(CancellationToken.None);
    }
}
