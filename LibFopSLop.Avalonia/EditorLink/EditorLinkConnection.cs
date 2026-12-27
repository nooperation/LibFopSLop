using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>
    /// One connected program: JSON-RPC 2.0 in text messages. Nothing it asks is answered, and nothing is sent to it, before it
    /// has answered the challenge (<see cref="EditorLinkChallenge"/>).
    /// </summary>
    internal sealed class EditorLinkConnection
    {
        public const int MaximumMessage = 4 * 1024 * 1024;
        private const int MostWaitingToSend = 512;
        private const int MostRunning = 32;
        private const string HandshakeId = "rpc_1000";

        private static readonly JsonSerializerOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static readonly JsonDocumentOptions s_reading = new() { MaxDepth = 32 };

        private readonly WebSocket _socket;
        private readonly IEditorLinkHost _host;
        private readonly TimeSpan _handshakeTime;
        private readonly Channel<string> _outgoing = Channel.CreateBounded<string>(new BoundedChannelOptions(MostWaitingToSend) { SingleReader = true });
        private readonly CancellationTokenSource _stop;
        private EditorLinkChallenge? _challenge;
        private int _running;
        private volatile bool _isAccepted;

        public EditorLinkConnection(int id, WebSocket socket, IEditorLinkHost host, TimeSpan handshakeTime, CancellationToken token)
        {
            Id = id;
            _socket = socket;
            _host = host;
            _handshakeTime = handshakeTime;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        }

        public int Id { get; }

        public bool IsAccepted => _isAccepted;

        /// <summary>Name and version of the program, as it says.</summary>
        public string Program { get; private set; } = string.Empty;

        /// <summary>Until the connection ends, whoever ends it.</summary>
        public async Task RunAsync()
        {
            var sending = SendAllAsync();
            using var deadline = new Timer(_ => RefuseLate(), null, _handshakeTime, Timeout.InfiniteTimeSpan);
            try
            {
                using (_challenge = EditorLinkChallenge.Create())
                {
                    var session = _host.DescribeSession();
                    session["challenge"] = _challenge.Path;
                    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = HandshakeId, ["method"] = "session.handshake", ["params"] = session });
                    await ReceiveAllAsync(untilAccepted: true).ConfigureAwait(false);
                }

                if (_isAccepted)
                {
                    await ReceiveAllAsync(untilAccepted: false).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                DiagnosticsHub.Record("editor-link", "Connection ended.", new { Id, error = exception.Message });
            }
            finally
            {
                _outgoing.Writer.TryComplete();
                await Task.WhenAny(sending, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None)).ConfigureAwait(false);
                await _stop.CancelAsync().ConfigureAwait(false);
                _socket.Abort();
                if (_isAccepted)
                {
                    _isAccepted = false;
                    _host.Disconnected(Id);
                }
            }
        }

        public void Notify(string method, JsonObject? parameters)
        {
            if (_isAccepted)
            {
                Send(Envelope(method, parameters));
            }
        }

        /// <summary>For a message that goes to several programs.</summary>
        public void SendText(string message)
        {
            if (_isAccepted)
            {
                Enqueue(message);
            }
        }

        public static string Serialize(string method, JsonObject? parameters) => Envelope(method, parameters).ToJsonString(s_json);

        /// <summary>session.disconnect, then the end. Reasons: 0 normal, 1 editor closed, 2 protocol error, 3 too late, 4 internal.</summary>
        public void Close(int reason, string message)
        {
            Send(Envelope("session.disconnect", new JsonObject { ["reason"] = reason, ["message"] = message }));
            _outgoing.Writer.TryComplete();
        }

        private static JsonObject Envelope(string method, JsonObject? parameters)
        {
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters is not null)
            {
                message["params"] = parameters;
            }

            return message;
        }

        private void RefuseLate()
        {
            if (_isAccepted == false)
            {
                Close(3, "Handshake failed");
            }
        }

        private void Send(JsonNode message) => Enqueue(message.ToJsonString(s_json));

        private void Enqueue(string message)
        {
            if (_outgoing.Writer.TryWrite(message) == false && _outgoing.Reader.Completion.IsCompleted == false)
            {
                // Full: the program does not read any more. Closed already: nothing is lost either way.
                _outgoing.Writer.TryComplete();
            }
        }

        private async Task SendAllAsync()
        {
            try
            {
                await foreach (var message in _outgoing.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                {
                    await _socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, _stop.Token).ConfigureAwait(false);
                }

                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    patience.CancelAfter(TimeSpan.FromSeconds(1));
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, patience.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The receiving side ends the connection
            }

            if (_stop.IsCancellationRequested == false)
            {
                // Whoever was told to go has a moment to do it
                _stop.CancelAfter(TimeSpan.FromSeconds(2));
            }
        }

        private async Task ReceiveAllAsync(bool untilAccepted)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (untilAccepted == false || _isAccepted == false)
            {
                var part = await _socket.ReceiveAsync(buffer.AsMemory(), _stop.Token).ConfigureAwait(false);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                // A stranger has nothing long to say
                if (part.MessageType != WebSocketMessageType.Text || message.Length + part.Count > (_isAccepted ? MaximumMessage : 64 * 1024))
                {
                    Close(2, "Message refused");
                    return;
                }

                message.Write(buffer, 0, part.Count);
                if (part.EndOfMessage)
                {
                    Read(message.GetBuffer().AsMemory(0, (int)message.Length));
                    message.SetLength(0);
                }
            }
        }

        private void Read(ReadOnlyMemory<byte> data)
        {
            JsonObject? message;
            try
            {
                message = JsonNode.Parse(data.Span, documentOptions: s_reading) as JsonObject;
                // A name that comes twice is only found when it is looked up
                _ = message?.Count;
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException)
            {
                SendError(null, EditorLinkException.ParseError, "The message is not JSON.");
                return;
            }

            if (message is null)
            {
                SendError(null, EditorLinkException.InvalidRequest, "Batch requests are not supported.");
                return;
            }

            if (EditorLinkJson.Text(message, "jsonrpc") != "2.0")
            {
                return;
            }

            if (message.ContainsKey("method") == false)
            {
                if (_isAccepted == false && EditorLinkJson.Text(message, "id") == HandshakeId)
                {
                    ReadHandshake(message["result"] as JsonObject);
                }

                return;
            }

            var isRequest = message.TryGetPropertyValue("id", out var id);
            if (_isAccepted == false)
            {
                if (isRequest)
                {
                    SendError(id, EditorLinkException.Unauthorized, "Answer the handshake first.");
                }

                return;
            }

            if (Interlocked.Increment(ref _running) > MostRunning)
            {
                Interlocked.Decrement(ref _running);
                if (isRequest)
                {
                    SendError(id, EditorLinkException.RateLimited, "Too many requests at once.");
                }

                return;
            }

            _ = AnswerAsync(EditorLinkJson.Text(message, "method"), message["params"] as JsonObject ?? [], isRequest, id?.DeepClone());
        }

        private void ReadHandshake(JsonObject? result)
        {
            if (result is null || _challenge?.IsAnsweredBy(EditorLinkJson.Text(result, "challenge_response")) != true)
            {
                Close(2, "Invalid challenge response");
                return;
            }

            Program = $"{EditorLinkJson.Text(result, "client_name")} {EditorLinkJson.Text(result, "client_version")}".Trim();
            if (Program.Length > 80)
            {
                Program = Program[..80];
            }

            // Let in before it is told: what it asks on hearing it is answered
            _isAccepted = true;
            _host.Connected(Id, Program);
            Notify("session.ok", null);
        }

        private async Task AnswerAsync(string method, JsonObject parameters, bool isRequest, JsonNode? id)
        {
            try
            {
                var result = await _host.CallAsync(Id, method, parameters, _stop.Token).ConfigureAwait(false);
                if (isRequest)
                {
                    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new JsonObject() });
                }
            }
            catch (EditorLinkException refusal)
            {
                if (isRequest)
                {
                    SendError(id, refusal.Code, refusal.Message);
                }
            }
            catch (Exception exception)
            {
                if (isRequest && _stop.IsCancellationRequested == false)
                {
                    SendError(id, EditorLinkException.InternalError, ErrorText.Describe(exception));
                }
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        private void SendError(JsonNode? id, int code, string message)
        {
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
            });
        }
    }
}
