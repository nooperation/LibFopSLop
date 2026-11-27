using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ScriptPromptStore<(Guid ObjectId, Guid ItemId), ScriptPermissionRequest> _scriptPermissions;

        internal IReadOnlyList<ScriptPermissionRequest> PendingScriptPermissions => _scriptPermissions.Snapshot;

        internal async Task RequestScriptPermissionRevocationAsync(Guid objectId, ScriptPermissions permissions, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var body = SimMessages.RevokeScriptPermissions(_login!.Agent, _login.Session, objectId, (uint)permissions);
            await QueueObjectPacketAsync(MessageId.RevokePermissions, body, stop.Token).ConfigureAwait(false);
            _events.TryWrite(new ScriptPermissionRevocationRequestedEvent(objectId, permissions));
        }

        internal Task AnswerScriptPermissionsAsync(Guid requestId, ScriptPermissions permissions, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedObjectCommands) > ObjectCommandLimit)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ScriptPermissionException("ScriptPermissionCommandQueueFull");
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inbox.Writer.TryWrite(new ScriptPermissionAnswer(requestId, permissions, token, completion)) == false)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ScriptPermissionException("ScriptPermissionSessionClosed");
            }

            return completion.Task.WaitAsync(token);
        }

        private void ObserveScriptQuestion(Packet packet)
        {
            if (SimMessages.TryReadScriptQuestion(packet.Body, out var question) == false)
            {
                _events.TryWrite(new ScriptPermissionDiagnosticEvent("MalformedScriptPermissionRequest"));
                return;
            }

            Func<Guid, DateTimeOffset, ScriptPermissionRequest>? create = question.Questions == 0 ? null : (id, expiresAt) => new ScriptPermissionRequest(
                id,
                question.ObjectId,
                question.ItemId,
                question.ObjectName,
                question.OwnerName,
                (ScriptPermissions)question.Questions,
                question.ExperienceId,
                expiresAt);
            if (_scriptPermissions.Observe((question.ObjectId, question.ItemId), packet.Sequence, create, out var request) == true)
            {
                _events.TryWrite(new ScriptPermissionRequestEvent(request));
            }
        }

        private void HandleScriptPermissionAnswer(ScriptPermissionAnswer answer)
        {
            Interlocked.Decrement(ref _queuedObjectCommands);
            if (answer.Token.IsCancellationRequested == true)
            {
                answer.Completion.TrySetCanceled(answer.Token);
                return;
            }
            if (_closing == true || _ready == false || _objectPackets.Count >= ObjectCommandLimit)
            {
                answer.Completion.TrySetException(new ScriptPermissionException("ScriptPermissionAnswerUnavailable"));
                return;
            }

            if (_scriptPermissions.TryGet(answer.RequestId, out var request) == false)
            {
                answer.Completion.TrySetException(new ScriptPermissionException("ScriptPermissionRequestUnavailable"));
                return;
            }
            if ((answer.Permissions & ~request.Requested) != ScriptPermissions.None)
            {
                answer.Completion.TrySetException(new ScriptPermissionException("ScriptPermissionNotRequested"));
                return;
            }
            if (request.ExperienceId != Guid.Empty && answer.Permissions != ScriptPermissions.None)
            {
                answer.Completion.TrySetException(new ScriptPermissionException("ScriptPermissionExperienceGrantUnsupported"));
                return;
            }

            var body = SimMessages.AnswerScriptPermissions(_login!.Agent, _login.Session, request.ObjectId, request.ItemId, (uint)answer.Permissions);
            var sequence = _circuit.Send(MessageId.ScriptAnswerYes, body, true, false, Now);
            _objectPackets.Add(sequence);
            _scriptPermissions.Close(request.Id, "ReplyQueued");
            answer.Completion.TrySetResult();
        }

        private sealed record ScriptPermissionAnswer(Guid RequestId, ScriptPermissions Permissions, CancellationToken Token, TaskCompletionSource Completion) : Input;
    }
}
