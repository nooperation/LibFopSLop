using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class NearbyChatChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var ownerLocation = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var target = Clamp(ownerLocation.Position + new Vector3(2, 0, 0));
            if (observer.Avatar.Location is not { } observerLocation || (observerLocation.Position - target).Length() > 5)
            {
                await observer.Movement.TeleportWithinRegionAsync(target, cancellationToken: token);
            }

            var observerPosition = observer.Avatar.Location?.Position ?? Vector3.Zero;
            var ownerLegacy = await owner.Names.ResolveAgentNameAsync(owner.Avatar.Id, token);
            var ownerDisplay = await owner.Names.GetAsync(owner.Avatar.Id, token);
            using var observerChat = observer.Subscribe<NearbyChatEvent>();
            var observerReader = observerChat.ReadAllAsync(token).GetAsyncEnumerator(token);
            using var ownerChat = owner.Subscribe<NearbyChatEvent>();
            var ownerReader = ownerChat.ReadAllAsync(token).GetAsyncEnumerator(token);

            var shout = "LibFopSLop shout " + nonce;
            await owner.Chat.SendNearbyAsync(shout, NearbyChatKind.Shout, token);
            var received = await TryReadAsync(observerReader, shout, TimeSpan.FromSeconds(20), token);

            // The viewer starts ANIM_AGENT_SHOUT with the nearby shout; the simulator signals it to the peer.
            var shoutAnimation = Guid.Parse("6bd01860-4ebd-127a-bb3d-d1427e8e0c42");
            var animationCode = "AnimationNotObserved";
            using (var animationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try
                {
                    while (true)
                    {
                        var state = observer.Animations.GetObserved(owner.Avatar.Id);
                        if (state is not null && state.Animations.Any(item => item.Id == shoutAnimation))
                        {
                            animationCode = "ShoutAnimationObserved";
                            break;
                        }

                        await Task.Delay(200, animationDeadline.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }
            var ownerHearsObserver = "notSent";
            if (received is not null)
            {
                // The simulator reports whichever name it currently uses, which can be the display name.
                if (received.SenderName != ownerLegacy.FirstName && received.SenderName != ownerLegacy.FullName
                    && received.SenderName != ownerDisplay.DisplayName && received.SenderName != ownerDisplay.Username)
                {
                    throw new LiveCheckException("NearbyChatSenderMismatch:" + received.SenderName);
                }

                if ((received.Position - ownerLocation.Position).Length() > 30)
                {
                    throw new LiveCheckException("NearbyChatPositionMismatch");
                }

                var reply = "LibFopSLop reply " + nonce;
                await observer.Chat.SendNearbyAsync(reply, token);
                ownerHearsObserver = await TryReadAsync(ownerReader, reply, TimeSpan.FromSeconds(20), token) is null
                    ? "notDelivered"
                    : "delivered";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "nearby-chat",
                code = received is null ? "NearbyChatNotDelivered" : "NearbyChatDeliveredWithPosition",
                ownerName = ownerLegacy.FirstName,
                senderName = received?.SenderName,
                text = shout,
                kindReceived = received?.Kind.ToString(),
                position = received is null ? null : new { received.Position.X, received.Position.Y, received.Position.Z },
                ownerPosition = new { ownerLocation.Position.X, ownerLocation.Position.Y, ownerLocation.Position.Z },
                ownerHearsObserver,
                animation = animationCode,
                observerPosition = new { observerPosition.X, observerPosition.Y, observerPosition.Z },
                separation = (observerPosition - ownerLocation.Position).Length(),
            }));
        }

        private static Vector3 Clamp(Vector3 position)
        {
            return new Vector3(Math.Clamp(position.X, 1, 254), Math.Clamp(position.Y, 1, 254), Math.Clamp(position.Z, 1, 4000));
        }

        private static async Task<NearbyChatEvent?> TryReadAsync(System.Collections.Generic.IAsyncEnumerator<NearbyChatEvent> reader,
            string text, TimeSpan window, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(window);
            try
            {
                while (await reader.MoveNextAsync().AsTask().WaitAsync(deadline.Token))
                {
                    if (reader.Current.Text == text)
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}