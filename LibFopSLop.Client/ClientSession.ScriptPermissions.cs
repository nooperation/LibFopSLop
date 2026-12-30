using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int ScriptQuestionThrottleLimit = 5;
        private static readonly TimeSpan s_scriptQuestionThrottleInterval = TimeSpan.FromSeconds(10);
        private readonly ScriptPromptStore<(Guid ObjectId, Guid ItemId), ScriptPermissionRequest> _scriptPermissions;
        private readonly Dictionary<string, ScriptQuestionThrottleEntry> _scriptQuestionThrottleCurrent = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ScriptQuestionThrottleEntry> _scriptQuestionThrottlePrevious = new(StringComparer.Ordinal);
        private long _scriptQuestionThrottleWindow = -1;

        internal IReadOnlyList<ScriptPermissionRequest> PendingScriptPermissions => _scriptPermissions.Snapshot;

        internal async Task RequestScriptPermissionRevocationAsync(Guid target, ScriptPermissions permissions, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var body = SimMessages.RevokeScriptPermissions(_login!.Agent, _login.Session, target, (uint)permissions);
            await QueueObjectPacketToRegionAsync(target, MessageId.RevokePermissions, body, stop.Token).ConfigureAwait(false);
            _events.TryWrite(new ScriptPermissionRevocationRequestedEvent(target, permissions));
        }

        /// <summary>Revokes animation permissions from every script in the current region by targeting its region id.</summary>
        internal Task RequestRegionScriptPermissionRevocationAsync(ScriptPermissions permissions, CancellationToken token)
        {
            if (_regionId == Guid.Empty)
            {
                throw new ScriptPermissionException("ScriptPermissionRegionIdUnavailable");
            }

            return RequestScriptPermissionRevocationAsync(_regionId, permissions, token);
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
            if (WriteInbox(new ScriptPermissionAnswer(requestId, permissions, token, completion)) == false)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ScriptPermissionException("ScriptPermissionSessionClosed");
            }

            return completion.Task.WaitAsync(token);
        }

        /// <summary>
        /// The viewer's Mute button on a script-question notification: adds an OBJECT mute for the task and purges every
        /// queued question from that same source (llviewermessage.cpp:5690-5710 script_question_mute).
        /// </summary>
        public async Task MuteScriptQuestionAsync(Guid requestId, CancellationToken token)
        {
            if (_scriptPermissions.TryGet(requestId, out var request) == false)
            {
                throw new ScriptPermissionException("ScriptPermissionRequestUnavailable");
            }

            await MuteAskingObjectAsync(request.ObjectId, request.ObjectName, token).ConfigureAwait(false);
            foreach (var pending in _scriptPermissions.Snapshot.Where(item => item.ObjectId == request.ObjectId))
            {
                _scriptPermissions.Close(pending.Id, "Muted");
            }
        }

        /// <summary>
        /// Whether a blocked resident owns the object that asks. The message has only the name, and the official viewer does not
        /// look at the owner at all (process_script_question), though it does for dialogs.
        /// </summary>
        private bool IsOwnerMuted(string ownerName)
        {
            var owner = CleanFullName(ownerName);
            return owner.Length > 0 && _appliedMutes.Values.Concat(_serverMutes).Any(mute => mute.Type == ObjectMuteType.Agent
                && (mute.Flags & ObjectMuteFlags.DontMuteTextChat) == 0
                && string.Equals(CleanFullName(mute.Name), owner, StringComparison.OrdinalIgnoreCase));
        }

        private void DropQuestionsOfMutedOwners()
        {
            foreach (var pending in _scriptPermissions.Snapshot.Where(item => IsOwnerMuted(item.OwnerName)))
            {
                _scriptPermissions.Close(pending.Id, "Muted");
            }
        }

        private void ObserveScriptQuestion(Packet packet, ulong senderRegionHandle)
        {
            if (SimMessages.TryReadScriptQuestion(packet.Body, out var question) == false)
            {
                _events.TryWrite(new ScriptPermissionDiagnosticEvent("MalformedScriptPermissionRequest"));
                return;
            }

            if (HoldsQuestion(new HeldQuestion(null, question, packet.Sequence, senderRegionHandle)) == false)
            {
                AcceptScriptQuestion(question, packet.Sequence, senderRegionHandle);
            }
        }

        private void AcceptScriptQuestion(SimScriptQuestion question, uint sequence, ulong senderRegionHandle)
        {
            if (IsMuted(question.ObjectId, question.ObjectName) == true || IsOwnerMuted(question.OwnerName) == true)
            {
                return;
            }
            if (IsScriptQuestionThrottled(question) == true)
            {
                _events.TryWrite(new ScriptPermissionDiagnosticEvent("ScriptPermissionThrottled"));
                return;
            }

            // The viewer only raises a notification when at least one requested bit is known,
            // and the reply offer contains just the known bits.
            var known = question.Questions & (uint)ScriptsClient.SupportedPermissions;
            Func<Guid, DateTimeOffset, ScriptPermissionRequest>? create = known == 0 ? null : (id, expiresAt) => new ScriptPermissionRequest(
                id,
                question.ObjectId,
                question.ItemId,
                question.ObjectName,
                question.OwnerName,
                (ScriptPermissions)known,
                question.ExperienceId,
                expiresAt)
            {
                SenderRegionHandle = senderRegionHandle,
            };
            if (_scriptPermissions.Observe((question.ObjectId, question.ItemId), sequence, create, out var request) == true)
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

            var body = SimMessages.AnswerScriptPermissions(_login!.Agent, _login.Session, request.ObjectId, request.ItemId, (uint)answer.Permissions);
            try
            {
                SendPacketFromActor(request.SenderRegionHandle, MessageId.ScriptAnswerYes, body);
            }
            catch (ObjectException error)
            {
                answer.Completion.TrySetException(new ScriptPermissionException(error.Code));
                return;
            }

            _scriptPermissions.Close(request.Id, "ReplyQueued");
            answer.Completion.TrySetResult();
        }

        /// <summary>
        /// Mirrors LLKeyThrottle: a key is blocked once its current count plus the decaying previous-window
        /// count exceeds five, and it stays blocked through the following window.
        /// </summary>
        private bool IsScriptQuestionThrottled(SimScriptQuestion question)
        {
            var now = Now;
            var window = now.Ticks / s_scriptQuestionThrottleInterval.Ticks;
            if (window != _scriptQuestionThrottleWindow)
            {
                if (window == _scriptQuestionThrottleWindow + 1)
                {
                    _scriptQuestionThrottlePrevious.Clear();
                    foreach (var entry in _scriptQuestionThrottleCurrent)
                    {
                        _scriptQuestionThrottlePrevious[entry.Key] = entry.Value;
                    }
                }
                else
                {
                    _scriptQuestionThrottlePrevious.Clear();
                }

                _scriptQuestionThrottleCurrent.Clear();
                _scriptQuestionThrottleWindow = window;
            }

            var key = ScriptQuestionThrottleKey(question);
            var previousCount = _scriptQuestionThrottlePrevious.TryGetValue(key, out var previous) ? previous.Count : 0;
            var previousBlocked = previous?.Blocked ?? false;
            if (_scriptQuestionThrottleCurrent.TryGetValue(key, out var current) == false)
            {
                current = new ScriptQuestionThrottleEntry();
                _scriptQuestionThrottleCurrent.Add(key, current);
            }

            current.Count++;
            var timeInCurrent = (now.Ticks - window * s_scriptQuestionThrottleInterval.Ticks) / (double)s_scriptQuestionThrottleInterval.Ticks;
            var averageCount = current.Count + previousCount * (1.0 - timeInCurrent);
            current.Blocked |= averageCount > ScriptQuestionThrottleLimit;
            return current.Blocked || previousBlocked;
        }

        private string ScriptQuestionThrottleKey(SimScriptQuestion question)
        {
            // The viewer throttles by owner full name, except when the owner is this resident,
            // in which case it keys on the object id so one resident's many objects are separated.
            var owner = CleanFullName(question.OwnerName);
            return string.Equals(owner, _accountName, StringComparison.Ordinal) == true
                ? question.ObjectId.ToString("D")
                : owner;
        }

        /// <summary>LLCacheName::cleanFullName: "first Resident" is "first".</summary>
        private static string CleanFullName(string name)
        {
            const string ResidentSuffix = " Resident";
            return name.EndsWith(ResidentSuffix, StringComparison.Ordinal) ? name[..^ResidentSuffix.Length] : name;
        }

        private sealed class ScriptQuestionThrottleEntry
        {
            public int Count { get; set; }
            public bool Blocked { get; set; }
        }

        private sealed record ScriptPermissionAnswer(Guid RequestId, ScriptPermissions Permissions, CancellationToken Token, TaskCompletionSource Completion) : Input;
    }
}
