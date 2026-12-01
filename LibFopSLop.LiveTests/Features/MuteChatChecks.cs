using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MuteChatChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var ownerLocation = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var target = new Vector3(Math.Clamp(ownerLocation.Position.X + 2, 1, 254), ownerLocation.Position.Y, ownerLocation.Position.Z);
            if (observer.Avatar.Location is not { } observerLocation || (observerLocation.Position - target).Length() > 5)
            {
                await observer.Movement.TeleportWithinRegionAsync(target, cancellationToken: token);
            }

            var display = await observer.Names.GetAsync(observer.Avatar.Id, token);
            var label = string.IsNullOrWhiteSpace(display.Username)
                ? (await observer.Names.ResolveAgentNameAsync(observer.Avatar.Id, token)).FirstName
                : display.Username;
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var mutedText = "LibFopSLop muted " + nonce;
            var unmutedText = "LibFopSLop unmuted " + nonce;
            using var ownerChat = owner.Subscribe<NearbyChatEvent>();

            await owner.Chat.AddServerMuteAsync(observer.Avatar.Id, label, ObjectMuteType.Agent, 0, token);
            await observer.Chat.SendNearbyAsync(mutedText, NearbyChatKind.Shout, token);

            // One continuous enumeration: unmuting happens on a timer so no read is cancelled mid-flight.
            var heardMuted = false;
            var heardUnmuted = false;
            NearbyChatEvent? unmuted = null;
            using var hard = CancellationTokenSource.CreateLinkedTokenSource(token);
            hard.CancelAfter(TimeSpan.FromSeconds(45));
            var unmuteTask = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(8), token);
                await owner.Chat.RemoveServerMuteAsync(observer.Avatar.Id, label, token);
                await observer.Chat.SendNearbyAsync(unmutedText, NearbyChatKind.Shout, token);
            }, token);
            try
            {
                await foreach (var chat in ownerChat.ReadAllAsync(hard.Token))
                {
                    if (chat.Text == mutedText)
                    {
                        heardMuted = true;
                    }

                    if (chat.Text == unmutedText)
                    {
                        unmuted = chat;
                        heardUnmuted = true;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (hard.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            await unmuteTask;
            if (heardMuted == true)
            {
                throw new LiveCheckException("MutedChatWasDelivered");
            }

            if (heardUnmuted == false || unmuted is null)
            {
                throw new LiveCheckException("UnmutedChatNotDelivered");
            }

            // The viewer auto-removes an agent mute when an IM is sent to that agent (llimview.cpp:2090-2107).
            using var autoRemoved = owner.Subscribe<MuteListAutoRemovedEvent>();
            await owner.Chat.AddServerMuteAsync(observer.Avatar.Id, label, ObjectMuteType.Agent, 0, token);
            await owner.Chat.SendDirectAsync(observer.Avatar.Id, "LibFopSLop mute auto-remove " + nonce, token);
            var autoRemoveCode = "AutoRemoveNotObserved";
            using (var autoDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                try
                {
                    await foreach (var removed in autoRemoved.ReadAllAsync(autoDeadline.Token))
                    {
                        if (removed.AgentId == observer.Avatar.Id)
                        {
                            autoRemoveCode = owner.Chat.ServerMutes.Any(mute => mute.Id == observer.Avatar.Id)
                                ? "AutoRemoveEventButMuteStillListed"
                                : "ImAutoRemovedMute";
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "mute-chat",
                code = "MutedChatSuppressedAndUnmutedChatDelivered",
                autoRemove = autoRemoveCode,
                mutedName = label,
                mutedTextHeard = false,
                unmutedTextHeard = true,
                sender = unmuted.SenderName,
                position = new { unmuted.Position.X, unmuted.Position.Y, unmuted.Position.Z },
            }));
        }
    }
}
