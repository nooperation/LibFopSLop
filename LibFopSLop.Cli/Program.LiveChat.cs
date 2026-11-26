using System.Diagnostics;
using System.Threading.Channels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<int> VerifyChatAsync(SmokeClientProfile first, SmokeClientProfile second, bool verifyMessaging, CancellationToken token)
        {
            var firstName = NormalizeChatAccount(first.Username);
            var secondName = NormalizeChatAccount(second.Username);
            if (string.Equals(firstName, secondName, StringComparison.OrdinalIgnoreCase))
            {
                WriteSmokeEvent("failure", "ChatCheckRequiresDistinctAccounts");
                return 2;
            }

            var timer = Stopwatch.StartNew();
            var firstClient = new SecondLifeClient();
            var secondClient = new SecondLifeClient();
            var toFirst = new ChatProbe(secondName);
            var toSecond = new ChatProbe(firstName);
            var firstEvents = ObserveChatCheckAsync(firstClient, toFirst, 1, timer);
            var secondEvents = ObserveChatCheckAsync(secondClient, toSecond, 2, timer);
            var activeClient = 1;
            var chatPassed = false;
            LogoutOutcome[] logout;

            try
            {
                await firstClient.ConnectAsync(first.Username, first.Credential, first.Location!, token);
                activeClient = 2;
                await secondClient.ConnectAsync(second.Username, second.Credential, second.Location!, token);

                var forward = await VerifyDirectionAsync(firstClient, toSecond, 1, timer, token);
                var reverse = await VerifyDirectionAsync(secondClient, toFirst, 2, timer, token);
                chatPassed = forward && reverse;
                if (verifyMessaging)
                {
                    var messagingPassed = await VerifyMessagingAsync(firstClient, secondClient, toFirst, toSecond, timer, token);
                    chatPassed &= messagingPassed;
                    if (firstName.Equals("badcoder Resident", StringComparison.OrdinalIgnoreCase)
                        && secondName.Equals("nopbot Resident", StringComparison.OrdinalIgnoreCase))
                    {
                        chatPassed &= await VerifyResidentInventoryOfferAsync(firstClient, secondClient, toSecond, timer, token);
                    }
                }
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent("startup-result", error.Code, error.Stage, timer.ElapsedMilliseconds, client: activeClient);
            }
            catch (GridException error)
            {
                WriteSmokeEvent("messaging", error.Code.ToString(), elapsedMs: timer.ElapsedMilliseconds, httpStatus: error.HttpStatus);
                chatPassed = false;
            }
            catch (ConferenceException error)
            {
                WriteSmokeEvent("messaging", error.Code, elapsedMs: timer.ElapsedMilliseconds);
                chatPassed = false;
            }
            catch (TimeoutException)
            {
                WriteSmokeEvent("messaging", "ConferenceStartTimedOut", elapsedMs: timer.ElapsedMilliseconds);
                chatPassed = false;
            }
            finally
            {
                logout = await Task.WhenAll(CloseChatCheckClientAsync(firstClient, firstEvents, 1, timer),
                    CloseChatCheckClientAsync(secondClient, secondEvents, 2, timer));
            }

            token.ThrowIfCancellationRequested();
            var succeeded = chatPassed && logout.All(outcome => outcome == LogoutOutcome.PeerConfirmed);
            return succeeded ? 0 : 1;
        }

        private static async Task<bool> VerifyDirectionAsync(SecondLifeClient sender, ChatProbe recipient, int client,
            Stopwatch timer, CancellationToken token)
        {
            try
            {
                await sender.Chat.SendNearbyAsync(recipient.Text, token);
                WriteSmokeEvent("chat", "Queued", elapsedMs: timer.ElapsedMilliseconds, client: client);
            }
            catch (InvalidOperationException)
            {
                WriteSmokeEvent("chat", "QueueFailed", elapsedMs: timer.ElapsedMilliseconds, client: client);
                return false;
            }

            string result;
            try
            {
                result = await recipient.Result.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            }
            catch (TimeoutException)
            {
                result = Volatile.Read(ref recipient.SenderMismatch) ? "SenderMismatch" : "RecipientTimedOut";
            }

            WriteSmokeEvent("chat", result, elapsedMs: timer.ElapsedMilliseconds, client: client);
            return result == "RecipientReceived";
        }

        private static async Task ObserveChatCheckAsync(SecondLifeClient client, ChatProbe inbound, int role, Stopwatch timer)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
                WriteSmokeUpdate(update, timer.ElapsedMilliseconds, role);
                if (update is NearbyChatEvent or InstantMessageReceivedEvent or ConferenceInvitationEvent or ConferenceMessageReceivedEvent
                    or InstantMessageTypingEvent or TeleportMessageEvent or InventoryOfferEvent)
                {
                    inbound.Messages.Writer.TryWrite(update);
                }

                switch (update)
                {
                    case ConnectionEvent { Stage: ConnectionStage.Closed }:
                        inbound.Result.TrySetResult("RecipientDisconnected");
                        break;
                    case ChatAcknowledgedEvent:
                        WriteSmokeEvent("chat-transport", "SimulatorAcknowledged", elapsedMs: timer.ElapsedMilliseconds, client: role);
                        break;
                    case ChatDeliveryUnconfirmedEvent:
                        WriteSmokeEvent("chat-transport", "SimulatorAckExpired", elapsedMs: timer.ElapsedMilliseconds, client: role);
                        break;
                    case NearbyChatEvent { Source: ChatSource.Agent, Kind: NearbyChatKind.Normal } chat when chat.Text == inbound.Text:
                        if (chat.SourceId != Guid.Empty && string.Equals(NormalizeChatAccount(chat.SenderName), inbound.Sender, StringComparison.OrdinalIgnoreCase))
                        {
                            inbound.Result.TrySetResult("RecipientReceived");
                        }
                        else
                        {
                            Volatile.Write(ref inbound.SenderMismatch, true);
                        }

                        break;
                }
            }
        }

        private static async Task<LogoutOutcome> CloseChatCheckClientAsync(SecondLifeClient client, Task events, int role, Stopwatch timer)
        {
            LogoutOutcome outcome;
            try
            {
                outcome = await client.DisconnectAsync();
            }
            finally
            {
                await client.DisposeAsync();
                await events;
            }

            WriteSmokeEvent("logout-result", outcome.ToString(), elapsedMs: timer.ElapsedMilliseconds, client: role);
            return outcome;
        }

        private static string NormalizeChatAccount(string name)
        {
            var trimmed = name.Trim();
            var separator = trimmed.IndexOfAny([' ', '.', '_']);
            if (separator < 0)
            {
                return $"{trimmed} Resident";
            }

            return $"{trimmed[..separator]} {trimmed[(separator + 1)..].Trim()}";
        }

        private sealed class ChatProbe(string sender)
        {
            public string Sender { get; } = sender;
            public string Text { get; } = ProbeText();
            public TaskCompletionSource<string> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Channel<ClientEvent> Messages { get; } = Channel.CreateBounded<ClientEvent>(new BoundedChannelOptions(128)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
            });
            public bool SenderMismatch;
        }
    }
}
