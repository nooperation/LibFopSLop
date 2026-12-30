using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ScriptPromptStore<(Guid ObjectId, int Channel), ScriptDialogRequest> _scriptDialogs;
        internal IReadOnlyList<ScriptDialogRequest> PendingScriptDialogs => _scriptDialogs.Snapshot;

        internal Task AnswerScriptDialogAsync(Guid requestId, int buttonIndex, string? text, bool dismiss, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedObjectCommands) > ObjectCommandLimit)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ScriptDialogException("ScriptDialogCommandQueueFull");
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (WriteInbox(new ScriptDialogAnswer(requestId, buttonIndex, text, dismiss, token, completion)) == false)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ScriptDialogException("ScriptDialogSessionClosed");
            }
            return completion.Task.WaitAsync(token);
        }

        internal async Task<ScriptDialogRequest> ReopenScriptDialogAsync(ScriptDialogRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<ScriptDialogRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (WriteInbox(new ScriptDialogReopen(request, completion)) == false)
            {
                throw new ScriptDialogException("ScriptDialogSessionClosed");
            }

            return await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }

        private void HandleScriptDialogReopen(ScriptDialogReopen reopen)
        {
            var request = reopen.Request;
            if (_closing == true || _ready == false)
            {
                reopen.Completion.TrySetException(new ScriptDialogException("ScriptDialogAnswerUnavailable"));
                return;
            }

            if (IsDialogMuted(request.ObjectId, request.ObjectName, request.OwnerIds) == true)
            {
                reopen.Completion.TrySetException(new ScriptDialogException("ScriptDialogMuted"));
                return;
            }

            reopen.Completion.TrySetResult(_scriptDialogs.Add(
                (request.ObjectId, request.Channel),
                (id, expiresAt) => request with { Id = id, ExpiresAt = expiresAt }));
        }

        /// <summary>
        /// The viewer's Mute button (-2) on a script dialog: add an OBJECT mute for the dialog's object and send no
        /// ScriptDialogReply (llviewermessage.cpp:6507-6522).
        /// </summary>
        public async Task MuteScriptDialogAsync(Guid requestId, CancellationToken token)
        {
            if (_scriptDialogs.TryGet(requestId, out var request) == false)
            {
                throw new ScriptDialogException("ScriptDialogRequestUnavailable");
            }

            await MuteAskingObjectAsync(request.ObjectId, request.ObjectName, token).ConfigureAwait(false);
        }

        private bool IsDialogMuted(Guid objectId, string objectName, IReadOnlyList<Guid> owners)
            => IsMuted(objectId, objectName) == true || owners.Any(owner => IsMuted(owner)) == true;

        private void ObserveScriptDialog(Packet packet, ulong senderRegionHandle)
        {
            if (SimMessages.TryReadScriptDialog(packet.Body, out var dialog) == false)
            {
                _events.TryWrite(new ScriptDialogDiagnosticEvent("MalformedScriptDialog"));
                return;
            }

            if (HoldsQuestion(new HeldQuestion(dialog, null, packet.Sequence, senderRegionHandle)) == false)
            {
                AcceptScriptDialog(dialog, packet.Sequence, senderRegionHandle);
            }
        }

        private void AcceptScriptDialog(SimScriptDialog dialog, uint sequence, ulong senderRegionHandle)
        {
            if (IsDialogMuted(dialog.ObjectId, dialog.ObjectName, dialog.OwnerIds) == true)
            {
                return;
            }

            const int MaximumButtons = 12;
            var buttons = Array.AsReadOnly(dialog.Buttons.Take(MaximumButtons).ToArray());
            var owners = Array.AsReadOnly(dialog.OwnerIds);
            // The store tracks sequences per object/channel but keeps older prompts, so the viewer's stacked dialogs
            // are all available while a stale retransmission is still ignored.
            if (_scriptDialogs.Observe((dialog.ObjectId, dialog.Channel), sequence, (id, expiresAt) =>
                new ScriptDialogRequest(id, dialog.ObjectId, dialog.FirstName, dialog.LastName, dialog.ObjectName, dialog.Message, dialog.Channel, dialog.ImageId, buttons, owners, expiresAt)
                {
                    SenderRegionHandle = senderRegionHandle,
                },
                out var request) == true)
            {
                _events.TryWrite(new ScriptDialogRequestEvent(request));
            }
        }

        private void HandleScriptDialogAnswer(ScriptDialogAnswer answer)
        {
            Interlocked.Decrement(ref _queuedObjectCommands);
            if (answer.Token.IsCancellationRequested == true)
            {
                answer.Completion.TrySetCanceled(answer.Token);
                return;
            }
            if (_closing == true || _ready == false || (answer.Dismiss == false && _objectPackets.Count >= ObjectCommandLimit))
            {
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogAnswerUnavailable"));
                return;
            }
            if (_scriptDialogs.TryGet(answer.RequestId, out var request) == false)
            {
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogRequestUnavailable"));
                return;
            }
            if (IsDialogMuted(request.ObjectId, request.ObjectName, request.OwnerIds) == true)
            {
                _scriptDialogs.Close(request.Id, "Muted");
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogMuted"));
                return;
            }
            if (answer.Dismiss == true)
            {
                _scriptDialogs.Close(request.Id, "Dismissed");
                answer.Completion.TrySetResult();
                return;
            }
            if (request.IsTextBox != (answer.Text is not null))
            {
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogReplyKindMismatch"));
                return;
            }

            var index = answer.ButtonIndex;
            if (answer.Text is not null)
            {
                index = Array.IndexOf(request.Buttons.ToArray(), SimMessages.ScriptTextBoxMarker);
            }
            if (index < 0 || index >= request.Buttons.Count)
            {
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogButtonUnavailable"));
                return;
            }

            var label = answer.Text ?? request.Buttons[index];
            if (label.Contains('\0') == true || Encoding.UTF8.GetByteCount(label) > byte.MaxValue - 1)
            {
                answer.Completion.TrySetException(new ScriptDialogException("ScriptDialogLabelUnsupported"));
                return;
            }
            var body = SimMessages.ReplyScriptDialog(_login!.Agent, _login.Session, request.ObjectId, request.Channel, index, label);
            try
            {
                SendPacketFromActor(request.SenderRegionHandle, MessageId.ScriptDialogReply, body);
            }
            catch (ObjectException error)
            {
                answer.Completion.TrySetException(new ScriptDialogException(error.Code));
                return;
            }

            _scriptDialogs.Close(request.Id, "ReplyQueued");
            answer.Completion.TrySetResult();
        }

        private sealed record ScriptDialogReopen(ScriptDialogRequest Request, TaskCompletionSource<ScriptDialogRequest> Completion) : Input;

        private sealed record ScriptDialogAnswer(Guid RequestId, int ButtonIndex, string? Text, bool Dismiss, CancellationToken Token, TaskCompletionSource Completion) : Input;
    }
}
