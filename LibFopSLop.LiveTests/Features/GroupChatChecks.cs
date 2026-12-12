using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GroupChatChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var ownerGroups = await WaitForMembershipsAsync(owner, token).ConfigureAwait(false);
            var observerGroups = await WaitForMembershipsAsync(observer, token).ConfigureAwait(false);
            var common = ownerGroups.Intersect(observerGroups).FirstOrDefault();
            if (common == Guid.Empty)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-chat",
                    code = "NoCommonGroup",
                    ownerGroups = ownerGroups.Count,
                    observerGroups = observerGroups.Count,
                }));
                return;
            }

            using var invitations = observer.Subscribe<ConferenceInvitationEvent>();
            using var observerStarted = observer.Subscribe<ChatSessionStartedEvent>();
            using var observerHistory = observer.Subscribe<ConferenceHistoryReceivedEvent>();
            using var ownerMessages = owner.Subscribe<GroupChatMessageEvent>();
            using var ownerParticipants = owner.Subscribe<ChatSessionParticipantsChangedEvent>();
            using var ownerSessionUpdates = owner.Subscribe<ChatSessionUpdatedEvent>();
            using var ownerEventReplies = owner.Subscribe<ChatSessionEventFailedEvent>();

            await owner.Groups.StartChatAsync(common, token).ConfigureAwait(false);
            var ownerSession = owner.Groups.GetChatSessionId(common)
                ?? throw new LiveCheckException("OwnerGroupSessionMissing");
            var nonce = $"group chat probe {Guid.NewGuid():N}";
            await owner.Groups.SendChatAsync(common, nonce, token).ConfigureAwait(false);

            var invitation = await TryReadOrNullAsync(invitations, update => update.ConferenceId == common, TimeSpan.FromSeconds(15), token)
                .ConfigureAwait(false) ?? throw new LiveCheckException("GroupChatInvitationMissing");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-chat",
                code = "OwnerSessionStarted",
                groupId = common,
                sessionId = ownerSession,
                invitation.ConferenceId,
                invitation.SenderId,
                invitation.SenderName,
                invitation.SessionName,
                invitation.InitialText,
            }));

            if (invitation.ConferenceId != common)
            {
                // The viewer classifies a session invitation as group chat when its session id is
                // also the group id; if the grid ever returns another id, surface it instead of
                // silently accepting a mismatch.
                throw new LiveCheckException("GroupChatInvitationIdMismatch");
            }

            await observer.Groups.StartChatAsync(common, token).ConfigureAwait(false);
            var observerSession = observer.Groups.GetChatSessionId(common)
                ?? throw new LiveCheckException("ObserverGroupSessionMissing");
            await observer.Groups.SendChatAsync(common, nonce + " reply", token).ConfigureAwait(false);
            var started = await TryReadOrNullAsync(observerStarted, update => update.SessionId == observerSession, TimeSpan.FromSeconds(15), token)
                .ConfigureAwait(false) ?? throw new LiveCheckException("GroupChatSessionStartNotObserved");
            var received = await TryReadOrNullAsync(ownerMessages, update => update.GroupId == common && update.Text.Contains(nonce, StringComparison.Ordinal), TimeSpan.FromSeconds(20), token)
                .ConfigureAwait(false) ?? throw new LiveCheckException("GroupChatMessageNotReceived");

            // The observer's join reaches the owner as a ChatterBoxSessionAgentListUpdates ENTER row (the
            // owner's own start reply seed happened before the observer joined).
            var enter = await TryReadOrNullAsync(
                ownerParticipants,
                update => update.SessionId == ownerSession
                    && update.Changes.Any(change => change.AgentId == observer.Avatar.Id && change.InSession),
                TimeSpan.FromSeconds(20),
                token).ConfigureAwait(false);
            var ownerParticipantsBeforeLeave = owner.Chat.GetSessionParticipants(ownerSession);
            var participants = observer.Chat.GetSessionParticipants(observerSession);

            // A session-wide moderation update is answered by ChatterBoxSessionUpdate on success and by a
            // failed ChatterBoxSessionEventReply when the caller lacks the event right; record either path.
            var moderationStatus = "posted";
            try
            {
                using var moderationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var moderationStop = CancellationTokenSource.CreateLinkedTokenSource(token, moderationDeadline.Token);
                await owner.Chat.UpdateConferenceModerationAsync(ownerSession, disallowVoice: true, moderationStop.Token).ConfigureAwait(false);
            }
            catch (GridException error)
            {
                moderationStatus = "Http" + error.HttpStatus;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                moderationStatus = "timed-out";
            }

            var sessionUpdate = await TryReadOrNullAsync(
                ownerSessionUpdates, update => update.SessionId == ownerSession, TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            var eventFailure = await TryReadOrNullAsync(
                ownerEventReplies, update => update.SessionId == ownerSession, TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            if (sessionUpdate is not null)
            {
                try
                {
                    using var restoreDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var restoreStop = CancellationTokenSource.CreateLinkedTokenSource(token, restoreDeadline.Token);
                    await owner.Chat.UpdateConferenceModerationAsync(ownerSession, disallowVoice: false, restoreStop.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is GridException or OperationCanceledException)
                {
                }
            }

            await observer.Groups.LeaveChatAsync(common, token).ConfigureAwait(false);
            var leave = await TryReadOrNullAsync(
                ownerParticipants,
                update => update.SessionId == ownerSession
                    && update.Changes.Any(change => change.AgentId == observer.Avatar.Id && change.InSession == false),
                TimeSpan.FromSeconds(20),
                token).ConfigureAwait(false);
            if (enter is null)
            {
                throw new LiveCheckException("GroupChatParticipantEnterNotObserved");
            }

            if (leave is null)
            {
                throw new LiveCheckException("GroupChatParticipantLeaveNotObserved");
            }

            var history = await TryReadOrNullAsync(
                observerHistory,
                update => update.SessionId == observerSession,
                TimeSpan.FromSeconds(20),
                token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-chat",
                code = "GroupChatJoinedByPeer",
                groupId = common,
                observerSession,
                started.SessionId,
                received.SenderName,
                received.Text,
                historyEntries = history?.Entries.Count,
                historyHasNonce = history?.Entries.Any(entry => entry.Text.Contains(nonce, StringComparison.Ordinal)),
                participants = participants.Count,
                participantIds = participants.Select(participant => participant.AgentId),
                participantEnterObserved = enter is not null,
                participantLeaveObserved = leave is not null,
                ownerParticipants = ownerParticipantsBeforeLeave.Count,
                ownerParticipantIds = ownerParticipantsBeforeLeave.Select(participant => participant.AgentId),
                moderationStatus,
                sessionUpdateObserved = sessionUpdate is not null,
                moderationEventFailed = eventFailure is not null,
                moderationFailureEvent = eventFailure?.Event,
                moderationFailureError = eventFailure?.Error,
            }));

            if (ownerParticipantsBeforeLeave.Count < 2)
            {
                throw new LiveCheckException("GroupChatParticipantsMissing");
            }
        }

        private static async Task<IReadOnlyList<Guid>> WaitForMembershipsAsync(SecondLifeClient client, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            while (client.Groups.Memberships.Count == 0)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                    throw new LiveCheckException("GroupMembershipsMissing");
                }
            }

            return client.Groups.Memberships.Select(membership => membership.GroupId).ToArray();
        }

        /// <summary>
        /// Reads one matching event with a real per-call timeout: the deadline is bound to the enumerator, so a
        /// missing event returns null instead of hanging until harness shutdown.
        /// </summary>
        private static async Task<T?> TryReadOrNullAsync<T>(
            EventSubscription<T> subscription,
            Func<T, bool> predicate,
            TimeSpan timeout,
            CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            await using var reader = subscription.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
            try
            {
                while (await reader.MoveNextAsync().ConfigureAwait(false))
                {
                    if (predicate(reader.Current))
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}
