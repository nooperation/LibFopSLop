using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using LibFopSLop.Avalonia.EditorLink;

namespace LibFopSLop.Avalonia.Tests;

public sealed class EditorLinkServerTests
{
    private static readonly CancellationToken s_token = CancellationToken.None;

    [Fact]
    public async Task AProgramOfTheSameUserIsLetInAndAnswered()
    {
        var host = new Host();
        await using var server = EditorLinkServer.Start(host, 0);
        using var socket = await ConnectAsync(server.Port);
        var handshake = await ReceiveAsync(socket);
        Assert.Equal("session.handshake", (string?)handshake["method"]);
        Assert.Equal("tester", (string?)handshake["params"]!["agent_name"]);
        var file = (string)handshake["params"]!["challenge"]!;
        Assert.StartsWith("sl_script_challenge_", Path.GetFileName(file));

        await AnswerAsync(socket, handshake, File.ReadAllText(file));
        Assert.Equal("session.ok", (string?)(await ReceiveAsync(socket))["method"]);
        Assert.Equal("Test Editor 1.2", Assert.Single(server.Connections).Program);

        await SendAsync(socket, """{"jsonrpc":"2.0","id":"a1","method":"echo","params":{"text":"ä\u2028"}}""");
        var answer = await ReceiveAsync(socket);
        Assert.Equal("a1", (string?)answer["id"]);
        Assert.Equal("ä\u2028", (string?)answer["result"]!["text"]);
        Assert.False(File.Exists(file));

        await SendAsync(socket, """{"jsonrpc":"2.0","id":7,"method":"refuse"}""");
        answer = await ReceiveAsync(socket);
        Assert.Equal(7, (int?)answer["id"]);
        Assert.Equal(EditorLinkException.Forbidden, (int?)answer["error"]!["code"]);

        await SendAsync(socket, """{"jsonrpc":"2.0","id":8,"method":"break"}""");
        Assert.Equal(EditorLinkException.InternalError, (int?)(await ReceiveAsync(socket))["error"]!["code"]);

        server.NotifyAll("object.update", new JsonObject { ["object_id"] = "x" });
        Assert.Equal("object.update", (string?)(await ReceiveAsync(socket))["method"]);
    }

    [Theory]
    [InlineData("{bad", EditorLinkException.ParseError)]
    [InlineData("""{"jsonrpc":"2.0","jsonrpc":"2.0","id":1}""", EditorLinkException.ParseError)]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"echo"}]""", EditorLinkException.InvalidRequest)]
    public async Task WhatIsNoRequestIsRefusedAndTheConnectionGoesOn(string message, int code)
    {
        await using var server = EditorLinkServer.Start(new Host(), 0);
        using var socket = await SignInAsync(server.Port);
        await SendAsync(socket, message);
        Assert.Equal(code, (int?)(await ReceiveAsync(socket))["error"]!["code"]);
        await SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"echo","params":{}}""");
        Assert.Equal(2, (int?)(await ReceiveAsync(socket))["id"]);
    }

    [Theory]
    [InlineData("11111111-2222-3333-4444-555555555555")]
    [InlineData("")]
    public async Task AWrongAnswerEndsTheConnection(string secret)
    {
        var host = new Host();
        await using var server = EditorLinkServer.Start(host, 0);
        using var socket = await ConnectAsync(server.Port);
        var handshake = await ReceiveAsync(socket);
        await SendAsync(socket, """{"jsonrpc":"2.0","id":1,"method":"echo","params":{}}""");
        Assert.Equal(EditorLinkException.Unauthorized, (int?)(await ReceiveAsync(socket))["error"]!["code"]);
        server.NotifyAll("object.publish", []);

        await AnswerAsync(socket, handshake, secret);
        var end = await ReceiveAsync(socket);
        Assert.Equal("session.disconnect", (string?)end["method"]);
        Assert.Equal(2, (int?)end["params"]!["reason"]);
        await AssertClosedAsync(socket);
        Assert.Equal(0, host.Calls);
        await WaitForAsync(() => File.Exists((string)handshake["params"]!["challenge"]!) == false);
    }

    [Fact]
    public async Task WhoDoesNotAnswerInTimeIsSentAway()
    {
        await using var server = EditorLinkServer.Start(new Host(), 0, TimeSpan.FromMilliseconds(200));
        using var socket = await ConnectAsync(server.Port);
        await ReceiveAsync(socket);
        Assert.Equal(3, (int?)(await ReceiveAsync(socket))["params"]!["reason"]);
        await AssertClosedAsync(socket);
    }

    [Fact]
    public async Task StoppingSaysGoodbye()
    {
        var server = EditorLinkServer.Start(new Host(), 0);
        using var socket = await SignInAsync(server.Port);
        var stopping = server.DisposeAsync().AsTask();
        var end = await ReceiveAsync(socket);
        Assert.Equal("session.disconnect", (string?)end["method"]);
        Assert.Equal(0, (int?)end["params"]!["reason"]);
        await AssertClosedAsync(socket);
        await stopping;
        using var late = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await late.ConnectAsync("127.0.0.1", server.Port, s_token));
    }

    [Theory]
    [InlineData("Host: localhost:9020", "Origin: https://example.com", "403")]
    [InlineData("Host: localhost:9020", "Origin: null", "403")]
    [InlineData("Host: example.com:9020", "X-Nothing: 1", "403")]
    [InlineData("X-Nothing: 1", "X-Other: 1", "403")]
    [InlineData("Host: localhost", "Host: localhost", "400")]
    [InlineData("Host: [::1]:9020", "X-Nothing: 1", "101")]
    [InlineData("Host: 127.0.0.1", "X-Nothing: 1", "101")]
    public void WebPagesAndForeignNamesAreRefused(string first, string second, string status)
    {
        var (response, isOpen) = EditorLinkUpgrade.Answer(
            $"GET / HTTP/1.1\r\n{first}\r\n{second}\r\nUpgrade: websocket\r\nConnection: keep-alive, Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n");
        Assert.StartsWith($"HTTP/1.1 {status} ", response);
        Assert.Equal(status == "101", isOpen);
        if (isOpen)
        {
            // The example of RFC 6455, 1.3
            Assert.Contains("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n", response);
        }
    }

    [Fact]
    public void OnlyTheUserCanReadTheChallenge()
    {
        using var challenge = EditorLinkChallenge.Create();
        Assert.False(challenge.IsAnsweredBy(null));
        Assert.False(challenge.IsAnsweredBy(Guid.NewGuid().ToString()));
        Assert.True(challenge.IsAnsweredBy(File.ReadAllText(challenge.Path) + "\n"));
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = new FileInfo(challenge.Path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rule = Assert.Single(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
            Assert.Equal(identity.User, rule.IdentityReference);
        }
    }

    private static async Task<ClientWebSocket> SignInAsync(int port)
    {
        var socket = await ConnectAsync(port);
        var handshake = await ReceiveAsync(socket);
        await AnswerAsync(socket, handshake, File.ReadAllText((string)handshake["params"]!["challenge"]!));
        Assert.Equal("session.ok", (string?)(await ReceiveAsync(socket))["method"]);
        return socket;
    }

    private static async Task<ClientWebSocket> ConnectAsync(int port)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://localhost:{port}"), s_token);
        return socket;
    }

    private static Task AnswerAsync(WebSocket socket, JsonNode handshake, string secret) => SendAsync(socket, new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = handshake["id"]!.DeepClone(),
        ["result"] = new JsonObject { ["client_name"] = "Test Editor", ["client_version"] = "1.2", ["challenge_response"] = secret },
    }.ToJsonString());

    private static Task SendAsync(WebSocket socket, string message) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, s_token);

    private static async Task<JsonNode> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var length = 0;
        WebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), s_token).WaitAsync(TimeSpan.FromSeconds(10), s_token);
            Assert.Equal(WebSocketMessageType.Text, part.MessageType);
            length += part.Count;
        }
        while (part.EndOfMessage == false);

        return JsonNode.Parse(buffer.AsSpan(0, length))!;
    }

    private static async Task AssertClosedAsync(WebSocket socket)
    {
        var part = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), s_token).WaitAsync(TimeSpan.FromSeconds(10), s_token);
        Assert.Equal(WebSocketMessageType.Close, part.MessageType);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, part.CloseStatus);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var wait = 0; wait < 100 && condition() == false; wait++)
        {
            await Task.Delay(50, s_token);
        }

        Assert.True(condition());
    }

    private sealed class Host : IEditorLinkHost
    {
        private int _calls;

        public int Calls => _calls;

        public JsonObject DescribeSession() => new() { ["agent_name"] = "tester" };

        public Task<JsonNode?> CallAsync(int connectionId, string method, JsonObject parameters, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            return method switch
            {
                "echo" => Task.FromResult<JsonNode?>(parameters.DeepClone()),
                "refuse" => throw new EditorLinkException(EditorLinkException.Forbidden, "no"),
                _ => throw new InvalidOperationException("broken"),
            };
        }

        public void Connected(int connectionId, string program)
        {
        }

        public void Disconnected(int connectionId)
        {
        }
    }
}
