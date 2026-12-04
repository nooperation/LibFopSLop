using System.Text.Json;
using LibFopSLop.Client;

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
            await using var invitationReader = invitations.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var startedReader = observerStarted.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var historyReader = observerHistory.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var messageReader = ownerMessages.ReadAllAsync(token).GetAsyncEnumerator(token);

            await owner.Groups.StartChatAsync(common, token).ConfigureAwait(false);
            var ownerSession = owner.Groups.GetChatSessionId(common)
                ?? throw new LiveCheckException("OwnerGroupSessionMissing");
            var nonce = $"group chat probe {Guid.NewGuid():N}";
            await owner.Groups.SendChatAsync(common, nonce, token).ConfigureAwait(false);

            var invitation = await TryReadAsync(invitationReader, update => update.ConferenceId == common, TimeSpan.FromSeconds(15), token)
                .ConfigureAwait(false);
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
            var started = await TryReadAsync(startedReader, update => update.SessionId == observerSession, TimeSpan.FromSeconds(15), token)
                .ConfigureAwait(false);
            var received = await TryReadAsync(messageReader, update => update.GroupId == common && update.Text.Contains(nonce, StringComparison.Ordinal), TimeSpan.FromSeconds(20), token)
                .ConfigureAwait(false);
            var history = await TryReadOrNullAsync(
                historyReader,
                update => update.SessionId == observerSession,
                TimeSpan.FromSeconds(20),
                token).ConfigureAwait(false);
            var participants = observer.Chat.GetSessionParticipants(observerSession);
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
            }));

            if (participants.Count < 2)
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

        private static async Task<T?> TryReadOrNullAsync<T>(
            IAsyncEnumerator<T> reader,
            Func<T, bool> predicate,
            TimeSpan timeout,
            CancellationToken token)
            where T : class
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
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

        private static async Task<T> TryReadAsync<T>(
            IAsyncEnumerator<T> reader,
            Func<T, bool> predicate,
            TimeSpan timeout,
            CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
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
                throw new LiveCheckException("GroupChatEventTimeout");
            }

            throw new LiveCheckException("GroupChatEventMissing");
        }
    }
}
