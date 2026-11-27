using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record CapabilitiesGrantedEvent(IReadOnlyList<string> Names) : ClientEvent;

    public sealed record EventQueueDiagnosticEvent(string Code, int? HttpStatus = null,
        HttpRequestError? RequestError = null, int? Count = null) : ClientEvent;

    public sealed record SimulatorEvent(SimulatorQueueMessage Message) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly TaskCompletionSource<RegionContext> _queueReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private RegionCapabilities? _capabilities;
        private RegionContext? _regionContext;
        private CancellationTokenSource? _capabilityStop;
        private volatile bool _eventQueueReady;

        public IReadOnlyList<string> GetGrantedCapabilities()
        {
            return GetRegionContext().Grants.Names;
        }

        public async Task<CapabilityResponse> SendCapabilityAsync(string name, HttpMethod method, CancellationToken token,
            ReadOnlyMemory<byte>? body, string? contentType, string? resource)
        {
            var context = GetRegionContext();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var response = await _services.CapabilitiesHttp!.SendCapabilityAsync(context.Grants, name, method,
                cancel.Token, body, contentType, resource).ConfigureAwait(false);
            cancel.Token.ThrowIfCancellationRequested();
            return response;
        }

        private RegionContext GetRegionContext()
        {
            var context = _regionContext ?? throw new InvalidOperationException("No active region capabilities.");
            context.Token.ThrowIfCancellationRequested();
            return context;
        }

        private void StartCapabilities(Movement movement)
        {
            if (_services.CapabilitiesHttp is not { } http || _capabilities is not { } grants)
            {
                return;
            }

            _capabilityStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var context = new RegionContext(movement, grants, _capabilityStop.Token);
            _regionContext = context;
            if (grants.Contains("AgentPreferences"))
            {
                _ = Task.Run(() => InitializeHoverHeightAsync(http, context));
            }
            else
            {
                _events.TryWrite(new AvatarHoverInitializationEvent(false, "AgentPreferencesNotGranted"));
            }

            if (!grants.Contains("EventQueueGet"))
            {
                StopEventQueue("EventQueueNotGranted");
                return;
            }

            _ = Task.Run(() => PollEventQueueAsync(http, context));
        }

        private async Task PollEventQueueAsync(GridHttp http, RegionContext context)
        {
            var token = context.Token;
            LlsdXml.Value ack = new LlsdXml.Undefined();
            var failures = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var started = _services.Time.GetTimestamp();
                    try
                    {
                        var batch = await http.PollEventQueueAsync(context.Grants, ack, token).ConfigureAwait(false);
                        failures = 0;
                        var duplicate = ack is not LlsdXml.Undefined && ack.Equals(batch.Id);
                        var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!_inbox.Writer.TryWrite(new QueueBatch(context, batch, duplicate, consumed)))
                        {
                            return;
                        }

                        await consumed.Task.WaitAsync(token).ConfigureAwait(false);
                        ack = batch.Id;
                        if (duplicate)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
                        }
                    }
                    catch (GridException error)
                    {
                        var normalTimeout = _services.Time.GetElapsedTime(started) >= TimeSpan.FromSeconds(10)
                            && (error.HttpStatus is 499 or 500 or 502 or 503 or 504 || error is { Code: GridErrorCode.TransportFailure, HttpStatus: null, RequestError: null });
                        if (normalTimeout)
                        {
                            failures = 0;
                            continue;
                        }

                        var terminal = error.HttpStatus is 401 or 403 or 404 or 410 || ++failures >= 3;
                        _inbox.Writer.TryWrite(new QueueFailure(terminal, error));
                        if (terminal)
                        {
                            return;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(3 * failures), _services.Time, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private void HandleCapabilityInput(Input input)
        {
            switch (input)
            {
                case OutfitBaked baked:
                    HandleOutfitBake(baked);
                    break;
                case OutfitRuntimeCommand command:
                    HandleOutfitRuntimeCommand(command);
                    break;
                case QueueBatch batch:
                    if (!_closing)
                    {
                        DispatchEventBatch(batch);
                    }

                    batch.Consumed.TrySetResult();
                    break;
                case QueueFailure failure when !_closing:
                    if (failure.Terminal)
                    {
                        StopEventQueue("EventQueueFailed", failure.Error);
                    }
                    else
                    {
                        _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueRetry", failure.Error.HttpStatus, failure.Error.RequestError));
                    }

                    break;
                default:
                    HandleDisplayNameInput(input);
                    break;
            }
        }

        private void DispatchEventBatch(QueueBatch input)
        {
            if (!_eventQueueReady)
            {
                _eventQueueReady = true;
                _queueReady.TrySetResult(input.Context);
                _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueReady"));
            }

            if (input.Duplicate)
            {
                return;
            }

            if (input.Batch.MalformedCount > 0)
            {
                _events.TryWrite(new EventQueueDiagnosticEvent("EventQueueMalformedEntries", Count: input.Batch.MalformedCount));
            }

            foreach (var message in input.Batch.Messages)
            {
                ObserveInventoryCopyEvent(message);
                ObserveObjectScriptState(message);
                ObserveObjectPhysics(message, input.Context);
                HandleConversationEvent(message);
                if (_services.EnableDisplayNames || message.Name == "DisplayNameUpdate")
                {
                    HandleDisplayNameMessage(message);
                }

                if (_services.ReceiveSimulatorEvents)
                {
                    _events.TryWrite(new SimulatorEvent(message));
                }
            }
        }

        private void StopEventQueue(string code, GridException? error = null)
        {
            _eventQueueReady = false;
            _queueReady.TrySetException(new ConnectionException(_stage, code));
            _events.TryWrite(new EventQueueDiagnosticEvent(code, error?.HttpStatus, error?.RequestError));
            FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
        }

        private void CloseCapabilities()
        {
            var source = _capabilityStop;
            _capabilityStop = null;
            source?.Cancel();
            source?.Dispose();
            _queueReady.TrySetCanceled();
            FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
        }

        private sealed record RegionContext(Movement Movement, RegionCapabilities Grants, CancellationToken Token);
        private sealed record QueueBatch(RegionContext Context, EventQueueBatch Batch, bool Duplicate, TaskCompletionSource Consumed) : Input;
        private sealed record QueueFailure(bool Terminal, GridException Error) : Input;
    }
}
