using System.Numerics;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record DisplayNameSessionInfo(AvatarDisplayName Name, ulong RegionHandle, Vector3 Position, bool CanSet);

    public sealed record DisplayNameUpdatedEvent(AvatarDisplayNameUpdate Update) : ClientEvent;

    /// <summary>Emitted after a 409 SetDisplayName conflict triggers the viewer's name-cache refresh.</summary>
    public sealed record DisplayNameRefreshedEvent(AvatarDisplayName Name) : ClientEvent;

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

    public sealed record DisplayNameChangeResult(DisplayNameChangeOutcome Outcome, int? Status = null, string? Reason = null);

    internal sealed partial class ClientSession
    {
        public Task<DisplayNameSessionInfo> GetOwnDisplayNameAsync(CancellationToken token)
        {
            return _names.GetOwnDisplayNameAsync(token);
        }

        public Task<DisplayNameChangeResult> SetDisplayNameAsync(string newName, CancellationToken token)
        {
            return _names.SetDisplayNameAsync(newName, token);
        }

        private void HandleDisplayNameInput(Input input)
        {
            _names.HandleInput(input);
        }

        private void HandleDisplayNameMessage(SimulatorQueueMessage message)
        {
            _names.HandleMessage(message);
        }

        private void FinishNamePost(DisplayNameChangeOutcome outcome)
        {
            _names.FinishNamePost(outcome);
        }

        private void TickDisplayNames(TimeSpan now)
        {
            _names.Tick(now);
        }

        private sealed record NamePost(AvatarDisplayName Current, string NewName, CancellationToken Token, TaskCompletionSource<DisplayNameChangeResult> Completion) : Input;
        private sealed record NamePostFinished(GridException? Error) : Input;

        private sealed class DisplayNameController(ClientSession session)
        {
            private bool _nameAttempted;
            private NamePost? _namePost;
            private TimeSpan _nameDeadline;
            private bool _postAccepted;
            private AvatarDisplayNameReply? _nameReply;

            public async Task<DisplayNameSessionInfo> GetOwnDisplayNameAsync(CancellationToken token)
            {
                var context = await session._queueReady.Task.WaitAsync(token).ConfigureAwait(false);
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
                cancel.Token.ThrowIfCancellationRequested();
                var name = await session._services.CapabilitiesHttp!.GetDisplayNameAsync(context.Grants, context.Movement.Agent, cancel.Token).ConfigureAwait(false);
                cancel.Token.ThrowIfCancellationRequested();
                return new DisplayNameSessionInfo(name, context.Movement.RegionHandle, context.Movement.Position, context.Grants.Contains("SetDisplayName"));
            }

            public async Task<DisplayNameChangeResult> SetDisplayNameAsync(string newName, CancellationToken token)
            {
                var current = await GetOwnDisplayNameAsync(token).ConfigureAwait(false);
                var completion = new TaskCompletionSource<DisplayNameChangeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.ThrowIfCancellationRequested();
                if (session.WriteInbox(new NamePost(current.Name, newName, token, completion)) == false)
                {
                    return new(DisplayNameChangeOutcome.NotAvailable);
                }

                // Once posted, cancellation only stops the caller's wait; it cannot undo a change.
                return await completion.Task.WaitAsync(token).ConfigureAwait(false);
            }

            public void HandleInput(Input input)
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

            public void HandleMessage(SimulatorQueueMessage message)
            {
                switch (message.Name)
                {
                    case "DisplayNameUpdate":
                        if (GridHttp.ReadDisplayNameUpdate(message) is { } update)
                        {
                            session._nameCache.Add(update.Name, s_legacyDisplayNameLifetime);
                            session._events.TryWrite(new DisplayNameUpdatedEvent(update));
                        }
                        else
                        {
                            session._events.TryWrite(new DisplayNameDiagnosticEvent("InvalidDisplayNameUpdate"));
                        }

                        break;
                    case "SetDisplayNameReply":
                        var reply = GridHttp.ReadDisplayNameReply(message);
                        if (reply is null)
                        {
                            session._events.TryWrite(new DisplayNameDiagnosticEvent("InvalidSetDisplayNameReply"));
                        }
                        else if (_namePost is not null && _nameReply is null)
                        {
                            _nameReply = reply;
                            if (reply.Status == 409)
                            {
                                // The viewer's cached name was stale: flush it, re-request the name and invalidate name
                                // tags (llviewerdisplayname.cpp:149-157). The new answer
                                // replaces the cached name; name tags are the application's.
                                var context = session._regionContext;
                                if (context is not null)
                                {
                                    _ = Task.Run(() => RefreshOwnNameAfterConflictAsync(context.Grants));
                                }
                            }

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
                _nameDeadline = session.Now + TimeSpan.FromSeconds(45);
                var context = session._regionContext!;
                _ = Task.Run(() => PostNameAsync(context.Grants, request, context.Token));
            }

            private DisplayNameChangeOutcome? GetNamePostBlock(NamePost request)
            {
                if (session._eventQueueReady == false || session._closing == true || session._capabilities?.Contains("SetDisplayName") != true)
                {
                    return DisplayNameChangeOutcome.NotAvailable;
                }

                if (_nameAttempted == true)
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

                if (nextUpdate > session._services.Time.GetUtcNow())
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
                    await session._services.CapabilitiesHttp!.PostDisplayNameAsync(
                        grants,
                        request.Current.DisplayName,
                        request.NewName,
                        token,
                        session._services.DisplayNameLanguage).ConfigureAwait(false);
                    session.WriteInbox(new NamePostFinished(null));
                }
                catch (GridException error)
                {
                    session.WriteInbox(new NamePostFinished(error));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            }

            private void ConfirmNameReply()
            {
                if (_postAccepted == true && _nameReply is { } reply)
                {
                    FinishNamePost(reply.Status == 200 ? DisplayNameChangeOutcome.Confirmed : DisplayNameChangeOutcome.Rejected, reply.Status, reply.Reason);
                }
            }

            private async Task RefreshOwnNameAfterConflictAsync(RegionCapabilities grants)
            {
                try
                {
                    var agent = session._regionContext?.Movement.Agent ?? session._login?.Agent ?? Guid.Empty;
                    if (agent == Guid.Empty)
                    {
                        return;
                    }

                    var name = await session._services.CapabilitiesHttp!.GetDisplayNameAsync(grants, agent, session._stopToken).ConfigureAwait(false);
                    session._nameCache.Add(name, s_legacyDisplayNameLifetime);
                    session._events.TryWrite(new DisplayNameRefreshedEvent(name));
                }
                catch (OperationCanceledException)
                {
                }
                catch (GridException)
                {
                    session._events.TryWrite(new DisplayNameDiagnosticEvent("DisplayNameConflictRefreshFailed"));
                }
            }

            public void FinishNamePost(DisplayNameChangeOutcome outcome, int? status = null, string? reason = null)
            {
                _namePost?.Completion.TrySetResult(new(outcome, status, reason));
                _namePost = null;
            }

            public void Tick(TimeSpan now)
            {
                if (_namePost is not null && now >= _nameDeadline)
                {
                    FinishNamePost(DisplayNameChangeOutcome.Unconfirmed);
                }
            }

        }
    }
}
