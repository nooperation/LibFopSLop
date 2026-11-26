using System.Numerics;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record DisplayNameSessionInfo(AvatarDisplayName Name, ulong RegionHandle, Vector3 Position, bool CanSet);

    public sealed record DisplayNameUpdatedEvent(AvatarDisplayNameUpdate Update) : ClientEvent;

    public sealed record DisplayNameDiagnosticEvent(string Code, int? HttpStatus = null) : ClientEvent;

    public enum DisplayNameChangeOutcome
    {
        Confirmed,
        AlreadyCurrent,
        Cooldown,
        EligibilityUnknown,
        NotAvailable,
        AlreadyAttempted,
        Rejected,
        Unconfirmed,
    }

    public sealed record DisplayNameChangeResult(DisplayNameChangeOutcome Outcome, int? Status = null);

    internal sealed partial class ClientSession
    {
        private bool _nameAttempted;
        private NamePost? _namePost;
        private TimeSpan _nameDeadline;
        private bool _postAccepted;
        private int? _nameReply;

        public async Task<DisplayNameSessionInfo> GetOwnDisplayNameAsync(CancellationToken token)
        {
            var context = await _queueReady.Task.WaitAsync(token).ConfigureAwait(false);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            cancel.Token.ThrowIfCancellationRequested();
            var name = await _services.CapabilitiesHttp!.GetDisplayNameAsync(context.Grants, context.Movement.Agent, cancel.Token).ConfigureAwait(false);
            cancel.Token.ThrowIfCancellationRequested();
            return new DisplayNameSessionInfo(name, context.Movement.RegionHandle, context.Movement.Position, context.Grants.Contains("SetDisplayName"));
        }

        public async Task<DisplayNameChangeResult> SetDisplayNameAsync(string newName, CancellationToken token)
        {
            var current = await GetOwnDisplayNameAsync(token).ConfigureAwait(false);
            var completion = new TaskCompletionSource<DisplayNameChangeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.ThrowIfCancellationRequested();
            if (!_inbox.Writer.TryWrite(new NamePost(current.Name, newName, token, completion)))
            {
                return new(DisplayNameChangeOutcome.NotAvailable);
            }

            // Once posted, cancellation only stops the caller's wait; it cannot undo a change.
            return await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }

        private void HandleDisplayNameInput(Input input)
        {
            switch (input)
            {
                case NamePost request:
                    BeginNamePost(request);
                    break;
                case NamePostFinished finished when _namePost is not null:
                    if (finished.Error is { } error)
                    {
                        var rejected = error is { Code: GridErrorCode.HttpFailure, HttpStatus: >= 400 and < 500 };
                        FinishNamePost(rejected ? DisplayNameChangeOutcome.Rejected : DisplayNameChangeOutcome.Unconfirmed, error.HttpStatus);
                    }
                    else
                    {
                        _postAccepted = true;
                        ConfirmNameReply();
                    }

                    break;
            }
        }

        private void HandleDisplayNameMessage(SimulatorQueueMessage message)
        {
            switch (message.Name)
            {
                case "DisplayNameUpdate":
                    if (GridHttp.ReadDisplayNameUpdate(message) is { } update)
                    {
                        _events.TryWrite(new DisplayNameUpdatedEvent(update));
                    }
                    else
                    {
                        _events.TryWrite(new DisplayNameDiagnosticEvent("InvalidDisplayNameUpdate"));
                    }

                    break;
                case "SetDisplayNameReply":
                    var status = GridHttp.ReadDisplayNameReply(message);
                    if (status is null)
                    {
                        _events.TryWrite(new DisplayNameDiagnosticEvent("InvalidSetDisplayNameReply"));
                    }
                    else if (_namePost is not null && _nameReply is null)
                    {
                        _nameReply = status;
                        ConfirmNameReply();
                    }

                    break;
            }
        }
        private void BeginNamePost(NamePost request)
        {
            if (request.Token.IsCancellationRequested)
            {
                request.Completion.TrySetCanceled(request.Token);
                return;
            }

            if (GetNamePostBlock(request) is { } result)
            {
                request.Completion.TrySetResult(new(result));
                return;
            }

            _nameAttempted = true;
            _namePost = request;
            _nameDeadline = Now + TimeSpan.FromSeconds(45);
            var context = _regionContext!;
            _ = Task.Run(() => PostNameAsync(context.Grants, request, context.Token));
        }

        private DisplayNameChangeOutcome? GetNamePostBlock(NamePost request)
        {
            if (!_eventQueueReady || _closing || _capabilities?.Contains("SetDisplayName") != true)
            {
                return DisplayNameChangeOutcome.NotAvailable;
            }

            if (_nameAttempted)
            {
                return DisplayNameChangeOutcome.AlreadyAttempted;
            }

            if (request.Current.DisplayName == request.NewName)
            {
                return DisplayNameChangeOutcome.AlreadyCurrent;
            }

            if (request.Current.NextUpdate is not { } nextUpdate)
            {
                return DisplayNameChangeOutcome.EligibilityUnknown;
            }

            if (nextUpdate > _services.Time.GetUtcNow())
            {
                return DisplayNameChangeOutcome.Cooldown;
            }

            return null;
        }

        private async Task PostNameAsync(RegionCapabilities grants, NamePost request, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await _services.CapabilitiesHttp!.PostDisplayNameAsync(grants, request.Current.DisplayName, request.NewName, token).ConfigureAwait(false);
                _inbox.Writer.TryWrite(new NamePostFinished(null));
            }
            catch (GridException error)
            {
                _inbox.Writer.TryWrite(new NamePostFinished(error));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private void ConfirmNameReply()
        {
            if (_postAccepted && _nameReply is { } status)
            {
                FinishNamePost(status == 200 ? DisplayNameChangeOutcome.Confirmed : DisplayNameChangeOutcome.Rejected, status);
            }
        }

        private void FinishNamePost(DisplayNameChangeOutcome outcome, int? status = null)
        {
            _namePost?.Completion.TrySetResult(new(outcome, status));
            _namePost = null;
        }

        private void TickDisplayNames(TimeSpan now)
        {
            if (_namePost is not null && now >= _nameDeadline)
            {
                FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
            }
        }

        private sealed record NamePost(AvatarDisplayName Current, string NewName, CancellationToken Token,
            TaskCompletionSource<DisplayNameChangeResult> Completion) : Input;
        private sealed record NamePostFinished(GridException? Error) : Input;
    }
}
