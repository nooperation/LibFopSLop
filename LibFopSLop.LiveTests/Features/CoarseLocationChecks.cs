using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CoarseLocationChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            using var updates = observer.Subscribe<CoarseLocationsUpdatedEvent>();
            CoarseLocations? latest = null;
            var sawPeer = false;
            var sawPeerOverUdp = false;
            var sawPeerOverEventQueue = false;
            try
            {
                await foreach (var update in updates.ReadAllAsync(linked.Token))
                {
                    latest = update.Locations;
                    if (update.Locations.Avatars.Any(entry => entry.AgentId == owner.Avatar.Id) == true)
                    {
                        sawPeer = true;
                        if (update.FromEventQueue)
                        {
                            sawPeerOverEventQueue = true;
                        }
                        else
                        {
                            sawPeerOverUdp = true;
                        }

                        if (sawPeerOverUdp == true)
                        {
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (latest is null)
            {
                throw new LiveCheckException("CoarseLocationNeverReceived");
            }

            if (sawPeer == false)
            {
                throw new LiveCheckException("CoarseLocationMissingPeer");
            }

            // The legacy UDP message is on its way out (llviewerregion.h) while the modern viewer's map radar
            // relies on the EventQueueGet form; as of 2026-12-12 Second Life's simulator still delivered only
            // the UDP message in the sandbox, so the EventQueue form is logged but not required here.
            if (sawPeerOverUdp == false)
            {
                throw new LiveCheckException("CoarseLocationUdpFormNotObserved");
            }

            if (latest.YouIndex < 0)
            {
                throw new LiveCheckException("CoarseLocationYouIndexMissing");
            }

            var peerEntry = latest.Avatars.Single(entry => entry.AgentId == owner.Avatar.Id);
            if (peerEntry.X > 255 || peerEntry.Y > 255 || peerEntry.Z > 63)
            {
                throw new LiveCheckException("CoarseLocationOutOfRange");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "coarse-location",
                code = "PeerCoarseLocationObserved",
                youIndex = latest.YouIndex,
                preyIndex = latest.PreyIndex,
                avatarCount = latest.Avatars.Count,
                peerX = peerEntry.X,
                peerY = peerEntry.Y,
                peerZ = peerEntry.Z,
                udpFormObserved = sawPeerOverUdp,
                eventQueueFormObserved = sawPeerOverEventQueue,
            }));
        }
    }
}
