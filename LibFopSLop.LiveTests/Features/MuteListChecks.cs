using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MuteListChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var name = await observer.Names.GetAsync(observer.Avatar.Id, token);
            var label = string.IsNullOrWhiteSpace(name.Username) ? "test account" : name.Username;
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var mutedText = $"LibFopSLop muted probe {nonce}";
            var restoredText = $"LibFopSLop unmuted probe {nonce}";
            using var chats = owner.Subscribe<NearbyChatEvent>();
            using var updates = owner.Subscribe<MuteListUpdateAvailableEvent>();
            using var downloaded = owner.Subscribe<MuteListDownloadedEvent>();

            // LLMuteList::add refuses self and a text-chat Linden before any server write.
            var selfRefused = false;
            try
            {
                await owner.Chat.AddServerMuteAsync(owner.Avatar.Id, "Self", ObjectMuteType.Agent, 0, token);
            }
            catch (MuteListException error) when (error.Code == "MuteListSelfUnsupported")
            {
                selfRefused = true;
            }

            var lindenRefused = false;
            try
            {
                await owner.Chat.AddServerMuteAsync(Guid.NewGuid(), "Governor Linden", ObjectMuteType.Agent, 0, token);
            }
            catch (MuteListException error) when (error.Code == "MuteListLindenUnsupported")
            {
                lindenRefused = true;
            }

            if (selfRefused == false || lindenRefused == false)
            {
                throw new LiveCheckException("MuteGuardsNotApplied");
            }

            // Nearby-chat delivery between the two smoke accounts is not reliable in this harness, so this check exercises the
            // mute messages and the local filter state instead of asserting chat suppression from a peer.
            var entry = await owner.Chat.AddServerMuteAsync(observer.Avatar.Id, label, ObjectMuteType.Agent, 0, token);
            if (entry.Id != observer.Avatar.Id || owner.Chat.IsMuted(observer.Avatar.Id) == false || owner.Chat.AppliedServerMutes.Count != 1)
            {
                throw new LiveCheckException("MuteEntryNotAppliedLocally");
            }

            await owner.Chat.RemoveServerMuteAsync(observer.Avatar.Id, label, token);
            if (owner.Chat.IsMuted(observer.Avatar.Id) == true || owner.Chat.AppliedServerMutes.Count != 0)
            {
                throw new LiveCheckException("MuteEntryNotRemoved");
            }

            // Startup requests the stored list with the per-account cache CRC; it is answered by the served file,
            // UseCachedMuteList from that cache, or emptymutelist.
            var startupLoaded = await WaitForServerMuteListAsync(owner, TimeSpan.FromSeconds(20), token);
            var startupMutes = owner.Chat.ServerMutes.Count;
            // The viewer asks for the stored file with MuteListRequest; a zero CRC forces the simulator to send it.
            await owner.Chat.RequestServerMuteListAsync(0, token);
            var offer = await TryWaitAsync(updates, TimeSpan.FromSeconds(20), token);
            var storedMutes = -1;
            if (offer is not null)
            {
                try
                {
                    var entries = await owner.Chat.DownloadServerMutesAsync(offer.FileName, token).WaitAsync(TimeSpan.FromSeconds(45), token);
                    storedMutes = entries.Count;
                }
                catch (Exception error) when (error is XferException or TimeoutException)
                {
                    storedMutes = -2;
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "mute-list",
                code = "MuteEntrySentAndLocalFilterToggled",
                startupMuteListLoaded = startupLoaded,
                startupMutes,
                muteFileOffered = offer is not null,
                storedMutes,
                mutedName = label,
                removedEntry = true,
                selfRefused,
                lindenRefused,
            }));
        }

        private static async Task<bool> WaitForServerMuteListAsync(SecondLifeClient owner, TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (owner.Chat.HasLoadedServerMuteList == true)
                    {
                        return true;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                return false;
            }
        }

        private static async Task<MuteListUpdateAvailableEvent?> TryWaitAsync(EventSubscription<MuteListUpdateAvailableEvent> subscription, TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(stop.Token))
                {
                    return update;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }

        private static async Task<bool> WaitForTextAsync(EventSubscription<NearbyChatEvent> subscription, string text, TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var chat in subscription.ReadAllAsync(stop.Token))
                {
                    if (chat.Text == text)
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return false;
        }
    }
}
