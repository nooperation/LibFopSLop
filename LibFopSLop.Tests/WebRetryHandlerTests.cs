using System.Net;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests;

public sealed class WebRetryHandlerTests
{
    private readonly List<double> _waits = [];
    private readonly Grid _grid = new();

    [Fact]
    public async Task ARequestThatOnlyAsksIsSentAgainAfterPassingTroubles()
    {
        _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        _grid.Answers.Enqueue(() => throw new HttpRequestException(HttpRequestError.ResponseEnded));
        _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK));
        using var response = await SendAsync(HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([1, 2], _waits);
    }

    [Fact]
    public async Task ItGivesUpAfterFiveRepeatsWithTheLastAnswer()
    {
        for (var i = 0; i < 10; i++)
        {
            _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.BadGateway));
        }

        using var response = await SendAsync(HttpMethod.Get);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal([1, 2, 4, 5, 5], _waits);
        Assert.Equal(6, _grid.Bodies.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ARefusalIsNotAskedAgain(HttpStatusCode status)
    {
        _grid.Answers.Enqueue(() => new HttpResponseMessage(status));
        using var response = await SendAsync(HttpMethod.Get);
        Assert.Equal(status, response.StatusCode);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task AChangeIsRepeatedOnlyWhenItNeverLeft()
    {
        _grid.Answers.Enqueue(() => throw new HttpRequestException(HttpRequestError.ConnectionError));
        _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using (var response = await SendAsync(HttpMethod.Post, "NewFileAgentInventory"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        Assert.Equal(["body", "body"], _grid.Bodies);
        _grid.Answers.Enqueue(() => throw new HttpRequestException(HttpRequestError.ResponseEnded));
        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(HttpMethod.Put));
        Assert.Equal([1], _waits);
    }

    [Fact]
    public async Task APostThatOnlyAsksCountsAsAsking()
    {
        _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        _grid.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK));
        using var response = await SendAsync(HttpMethod.Post, "GetObjectCost");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["body", "body"], _grid.Bodies);
        Assert.All(_grid.Marks, mark => Assert.Equal("kept", mark));
    }

    [Fact]
    public async Task WhoHasARhythmOfTheirOwnIsLeftAlone()
    {
        _grid.Answers.Enqueue(() => throw new HttpRequestException(HttpRequestError.ConnectionError));
        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(HttpMethod.Get, "PersistentChatConversationsRequest"));
        Assert.Empty(_waits);
    }

    [Fact]
    public void TheServerMayNameTheWait()
    {
        Assert.Equal(TimeSpan.FromSeconds(12), WebRetryHandler.DelayAfter(0, TimeSpan.FromSeconds(12)));
        Assert.Equal(TimeSpan.FromSeconds(1), WebRetryHandler.DelayAfter(0, TimeSpan.FromMinutes(10)));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? capability = null)
    {
        var handler = new WebRetryHandler(_grid, (wait, _) =>
        {
            _waits.Add(wait.TotalSeconds);
            return Task.CompletedTask;
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(method, "https://example.test/cap/1");
        request.Headers.Add("X-Mark", "kept");
        if (method != HttpMethod.Get)
        {
            request.Content = new ReadOnlyMemoryContent("body"u8.ToArray());
        }

        if (capability is not null)
        {
            WebRetryHandler.Mark(request, capability);
        }

        return await client.SendAsync(request);
    }

    private sealed class Grid : HttpMessageHandler
    {
        public Queue<Func<HttpResponseMessage>> Answers { get; } = new();
        public List<string> Bodies { get; } = [];
        public List<string> Marks { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            Marks.Add(string.Join(',', request.Headers.GetValues("X-Mark")));
            return Answers.Dequeue()();
        }
    }
}
