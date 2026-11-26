using System.Diagnostics;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<bool> VerifyMessagingAsync(SecondLifeClient first, SecondLifeClient second, ChatProbe toFirst, ChatProbe toSecond, Stopwatch timer, CancellationToken token)
        {
            var firstId = first.GetAgentId();
            var secondId = second.GetAgentId();
            var passed = true;
            foreach (var kind in new[] { NearbyChatKind.Whisper, NearbyChatKind.Shout })
            {
                var text = ProbeText();
                await first.SendNearbyChatAsync(text, kind, token);
                passed &= await ObserveDeliveryAsync(toSecond, kind.ToString(), 1, timer, token,
                    update => update is NearbyChatEvent { Source: ChatSource.Agent } chat && chat.SourceId == firstId && chat.Kind == kind && chat.Text == text);

                text = ProbeText();
                await second.SendNearbyChatAsync(text, kind, token);
                passed &= await ObserveDeliveryAsync(toFirst, kind.ToString(), 2, timer, token,
                    update => update is NearbyChatEvent { Source: ChatSource.Agent } chat && chat.SourceId == secondId && chat.Kind == kind && chat.Text == text);
            }

            var direct = ProbeText();
            await first.SendInstantMessageAsync(secondId, direct, token);
            passed &= await ObserveDeliveryAsync(toSecond, "DirectIM", 1, timer, token,
                update => update is InstantMessageReceivedEvent im && im.SenderId == firstId && im.Text == direct);

            direct = ProbeText();
            await second.SendInstantMessageAsync(firstId, direct, token);
            passed &= await ObserveDeliveryAsync(toFirst, "DirectIM", 2, timer, token,
                update => update is InstantMessageReceivedEvent im && im.SenderId == secondId && im.Text == direct);

            WriteSmokeEvent("messaging", "ConferenceStarting", elapsedMs: timer.ElapsedMilliseconds, client: 1);
            var conference = await first.StartConferenceAsync([secondId], token);
            WriteSmokeEvent("messaging", "ConferenceStarted", elapsedMs: timer.ElapsedMilliseconds, client: 1);
            var initial = ProbeText();
            await first.SendConferenceMessageAsync(conference, initial, token);
            if (!await ObserveDeliveryAsync(toSecond, "ConferenceInvitation", 1, timer, token,
                update => update is ConferenceInvitationEvent invite && invite.ConferenceId == conference && invite.SenderId == firstId))
            {
                return false;
            }

            await second.AcceptConferenceAsync(conference, token);
            WriteSmokeEvent("messaging", "ConferenceAccepted", elapsedMs: timer.ElapsedMilliseconds, client: 2);

            var textAfterJoin = ProbeText();
            await first.SendConferenceMessageAsync(conference, textAfterJoin, token);
            passed &= await ObserveDeliveryAsync(toSecond, "ConferenceMessage", 1, timer, token,
                update => update is ConferenceMessageReceivedEvent chat && chat.ConferenceId == conference && chat.SenderId == firstId && chat.Text == textAfterJoin);

            textAfterJoin = ProbeText();
            await second.SendConferenceMessageAsync(conference, textAfterJoin, token);
            passed &= await ObserveDeliveryAsync(toFirst, "ConferenceMessage", 2, timer, token,
                update => update is ConferenceMessageReceivedEvent chat && chat.ConferenceId == conference && chat.SenderId == secondId && chat.Text == textAfterJoin);
            return passed;
        }

        private static async Task<bool> ObserveDeliveryAsync(
            ChatProbe recipient,
            string kind,
            int sender,
            Stopwatch timer,
            CancellationToken token,
            Func<ClientEvent, bool> matches)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                while (true)
                {
                    var update = await recipient.Messages.Reader.ReadAsync(deadline.Token);
                    if (matches(update))
                    {
                        WriteSmokeEvent("messaging", $"{kind}Received", elapsedMs: timer.ElapsedMilliseconds, client: sender);
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                WriteSmokeEvent("messaging", $"{kind}TimedOut", elapsedMs: timer.ElapsedMilliseconds, client: sender);
                return false;
            }
        }

        private static string ProbeText() => Guid.NewGuid().ToString("N");
    }
}