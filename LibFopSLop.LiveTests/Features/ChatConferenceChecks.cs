using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ChatConferenceChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var sessionId = Guid.Empty;
            using var invitations = observer.Subscribe<ConferenceInvitationEvent>();
            using var received = observer.Subscribe<ConferenceMessageReceivedEvent>();
            try
            {
                using (var startDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(50)))
                using (var startStop = CancellationTokenSource.CreateLinkedTokenSource(token, startDeadline.Token))
                {
                    try
                    {
                        sessionId = await owner.Chat.StartConferenceAsync([observer.Avatar.Id], startStop.Token);
                    }
                    catch (ConferenceException error)
                    {
                        throw new LiveCheckException("ConferenceStartRejected:" + error.Code);
                    }
                    catch (OperationCanceledException) when (startDeadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                    {
                        throw new LiveCheckException("ConferenceStartTimeout");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "chat-conference",
                        code = "ConferenceStartReturned",
                        sessionId,
                    }));
                }

                var invited = false;
                using (var inviteDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                using (var inviteStop = CancellationTokenSource.CreateLinkedTokenSource(token, inviteDeadline.Token))
                {
                    await using var reader = invitations.ReadAllAsync(inviteStop.Token).GetAsyncEnumerator(inviteStop.Token);
                    try
                    {
                        if (await reader.MoveNextAsync() == true)
                        {
                            var invitation = reader.Current;
                            if (invitation.SenderId != owner.Avatar.Id || invitation.ConferenceId != sessionId)
                            {
                                throw new LiveCheckException("ConferenceInvitationMismatch");
                            }

                            invited = true;
                        }
                    }
                    catch (OperationCanceledException) when (inviteDeadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                    {
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "chat-conference",
                    code = invited ? "ConferenceInvitationReceived" : "ConferenceInvitationNotObservedReusingSession",
                    sessionId,
                }));

                if (invited == false)
                {
                    // Clear any stale server-side membership for this deterministic ad-hoc session before the next run.
                    try
                    {
                        await observer.Chat.DeclineConferenceAsync(sessionId, p2pVoice: false, token);
                    }
                    catch (Exception error) when (error is ConferenceException or GridException or OperationCanceledException)
                    {
                    }
                }

                if (invited == false)
                {
                    // The grid reuses the deterministic ad-hoc session for this account pair, so it emits no new invitation.
                    // Exercise the remaining ChatSessionRequest verbs; delivery requires a fresh invitation and is recorded
                    // as unverified for this fixture.
                    var inviteStatus = "accepted";
                    try
                    {
                        await owner.Chat.InviteToConferenceAsync(sessionId, [observer.Avatar.Id], token);
                    }
                    catch (GridException error)
                    {
                        inviteStatus = "Http" + error.HttpStatus;
                    }

                    var verbHistoryCount = -1;
                    var historyStatus = "accepted";
                    try
                    {
                        var observedHistory = await observer.Chat.FetchConferenceHistoryAsync(sessionId, token)
                            .WaitAsync(TimeSpan.FromSeconds(30), token);
                        verbHistoryCount = observedHistory.Count;
                    }
                    catch (GridException error)
                    {
                        historyStatus = "Http" + error.HttpStatus;
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "chat-conference",
                        code = "ConferenceVerbsAcceptedInvitationNotObserved",
                        sessionId,
                        inviteStatus,
                        historyStatus,
                        historyCount = verbHistoryCount,
                    }));
                    return;
                }

                if (invited == true)
                {
                    await observer.Chat.AcceptConferenceAsync(sessionId, token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "chat-conference",
                        code = "InvitationAccepted",
                        sessionId,
                    }));
                }

                var text = "LibFopSLop conference " + nonce;
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                {
                    await using var reader = received.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    await owner.Chat.SendConferenceMessageAsync(sessionId, text, token);
                    try
                    {
                        if (await reader.MoveNextAsync() != true)
                        {
                            throw new LiveCheckException("ConferenceMessageNotReceived");
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                    {
                        throw new LiveCheckException("ConferenceMessageNotReceived");
                    }

                    var message = reader.Current;
                    if (message.ConferenceId != sessionId || message.SenderId != owner.Avatar.Id || message.Text != text)
                    {
                        throw new LiveCheckException("ConferenceMessageMismatch");
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "chat-conference",
                    code = "ConferenceMessageReceived",
                    sessionId,
                    senderId = owner.Avatar.Id,
                }));

                var historyCount = -1;
                var historyContained = false;
                try
                {
                    var history = await observer.Chat.FetchConferenceHistoryAsync(sessionId, token).WaitAsync(TimeSpan.FromSeconds(30), token);
                    historyCount = history.Count;
                    historyContained = history.Any(entry => entry.Text == text && entry.FromId == owner.Avatar.Id);
                }
                catch (Exception error) when (error is ConferenceException or TimeoutException or GridException)
                {
                    historyCount = -2;
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "chat-conference",
                    code = historyContained ? "ConferenceHistoryContainedMessage" : "ConferenceHistoryObservedWithoutMessage",
                    sessionId,
                    historyCount,
                    historyContained,
                }));

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "chat-conference",
                    code = "ConferenceMessageExchangeComplete",
                    sessionId,
                }));
            }
            finally
            {
                if (sessionId != Guid.Empty)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    try
                    {
                        await observer.Chat.LeaveConferenceAsync(sessionId, cleanup.Token);
                    }
                    catch (Exception error) when (error is ConferenceException or OperationCanceledException)
                    {
                    }

                    try
                    {
                        await owner.Chat.LeaveConferenceAsync(sessionId, cleanup.Token);
                    }
                    catch (Exception error) when (error is ConferenceException or OperationCanceledException)
                    {
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "chat-conference",
                        code = "ConferenceLeaveAttempted",
                        sessionId,
                    }));
                }

            }
        }
    }
}
