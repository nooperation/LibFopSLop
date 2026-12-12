using System.Text.Json;
using LibFopSLop.Cli;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class UseCachedMuteListChecks
    {
        private enum MuteLoadBranch
        {
            None,
            CachePreferred,
            FileOffered,
            ServerEmpty,
        }

        /// <summary>
        /// Logs the account out, places a probe mute in its per-account cache, reconnects and checks what the
        /// simulator answers to the startup MuteListRequest: UseCachedMuteList (the cache CRC matched or the
        /// server has no copy) or a MuteListUpdate file offer. The probe is removed from the server afterwards.
        /// Returns the first logout so the harness does not disconnect the bot twice.
        /// </summary>
        public static async Task<LogoutOutcome> RunAsync(SecondLifeClient client, SmokeClientProfile profile, string? location, CancellationToken token)
        {
            if (await WaitUntilAsync(() => client.Chat.HasLoadedServerMuteList, TimeSpan.FromSeconds(20), token) == false)
            {
                throw new LiveCheckException("MuteListNotLoaded");
            }

            var probeId = Guid.NewGuid();
            var probeName = "LibFopSLop cache probe " + probeId.ToString("N")[..8];
            await client.Chat.AddServerMuteAsync(probeId, probeName, ObjectMuteType.Agent, 0, token);
            if (client.Chat.IsMuted(probeId) == false || client.Chat.AppliedServerMutes.Any(entry => entry.Id == probeId) == false)
            {
                throw new LiveCheckException("ProbeMuteNotApplied");
            }

            // The UpdateMuteListEntry must reach the simulator (and its stored list) before the circuit closes.
            await Task.Delay(TimeSpan.FromSeconds(1), token);

            var firstLogout = await client.DisconnectAsync(token);
            if (firstLogout != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("MuteCacheFirstLogoutNotConfirmed");
            }

            var branch = "none";
            var reconnectCount = 0;
            var probePresent = false;
            var entries = 0;
            await using (var reconnect = new SecondLifeClient())
            {
                using var preferred = reconnect.Subscribe<MuteListCachePreferredEvent>();
                using var loaded = reconnect.Subscribe<MuteListCacheLoadedEvent>();
                using var update = reconnect.Subscribe<MuteListUpdateAvailableEvent>();
                using var downloaded = reconnect.Subscribe<MuteListDownloadedEvent>();
                using var cleared = reconnect.Subscribe<MuteListClearedEvent>();

                await reconnect.ConnectAsync(profile.Username, profile.Credential, location ?? "last", token);
                reconnectCount++;
                var first = await WaitForBranchAsync(preferred, update, cleared, TimeSpan.FromSeconds(45), token);
                if (first == MuteLoadBranch.CachePreferred)
                {
                    branch = "cache-preferred";
                    var restored = await WaitForEntriesAsync(loaded, TimeSpan.FromSeconds(10), token);
                    (probePresent, entries) = Probe(restored, probeId);
                    if (probePresent == false)
                    {
                        throw new LiveCheckException("MuteCacheEntriesNotRestored");
                    }
                }
                else if (first == MuteLoadBranch.FileOffered)
                {
                    // The simulator keeps its own stored file; the cache from the first session did not match
                    // its CRC. The client downloads the authoritative file and rewrites the cache from it.
                    branch = "file-offered";
                    var fetched = await WaitForEntriesAsync(downloaded, TimeSpan.FromSeconds(45), token);
                    (probePresent, entries) = Probe(fetched, probeId);
                    if (probePresent == false)
                    {
                        throw new LiveCheckException("MuteListDownloadDidNotCarryTheProbe");
                    }

                    var middleLogout = await reconnect.DisconnectAsync(token);
                    if (middleLogout != LogoutOutcome.PeerConfirmed)
                    {
                        throw new LiveCheckException("MuteCacheMiddleLogoutNotConfirmed");
                    }

                    // The cache now holds the server's canonical file; a second reconnect must be answered
                    // with UseCachedMuteList if the server compares the client CRC with its stored file.
                    await reconnect.ConnectAsync(profile.Username, profile.Credential, location ?? "last", token);
                    reconnectCount++;
                    var second = await WaitForBranchAsync(preferred, update, cleared, TimeSpan.FromSeconds(45), token);
                    if (second != MuteLoadBranch.CachePreferred)
                    {
                        throw new LiveCheckException(second switch
                        {
                            MuteLoadBranch.FileOffered => "UseCachedMuteListNotObservedAfterDownload",
                            MuteLoadBranch.ServerEmpty => "ServerReportsEmptyMuteListAfterDownload",
                            _ => "MuteListLoadNotObservedAfterDownload",
                        });
                    }

                    branch = "file-offered-then-preferred";
                    var restored = await WaitForEntriesAsync(loaded, TimeSpan.FromSeconds(10), token);
                    (probePresent, entries) = Probe(restored, probeId);
                    if (probePresent == false)
                    {
                        throw new LiveCheckException("MuteCacheEntriesNotRestoredAfterDownload");
                    }
                }
                else if (first == MuteLoadBranch.ServerEmpty)
                {
                    throw new LiveCheckException("ServerReportsEmptyMuteListAfterProbeMute");
                }
                else
                {
                    throw new LiveCheckException("MuteListLoadNotObserved");
                }

                // Remove this run's probe and any probe a failed earlier run left on the stored list.
                foreach (var leftover in reconnect.Chat.ServerMutes
                    .Where(entry => entry.Name.StartsWith("LibFopSLop cache probe ", StringComparison.Ordinal))
                    .ToArray())
                {
                    await reconnect.Chat.RemoveServerMuteAsync(leftover.Id, leftover.Name, token);
                }

                if (reconnect.Chat.IsMuted(probeId) == true
                    || reconnect.Chat.ServerMutes.Any(entry => entry.Name.StartsWith("LibFopSLop cache probe ", StringComparison.Ordinal)))
                {
                    throw new LiveCheckException("ProbeMuteNotRemoved");
                }

                var finalLogout = await reconnect.DisconnectAsync(token);
                if (finalLogout != LogoutOutcome.PeerConfirmed)
                {
                    throw new LiveCheckException("MuteCacheFinalLogoutNotConfirmed");
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "mute-cache-relogin",
                code = "UseCachedMuteListObserved",
                branch,
                probePresent,
                entries,
                reconnectCount,
                probeName,
            }));
            return firstLogout;
        }

        private static (bool Present, int Count) Probe(IReadOnlyList<ObjectMuteEntry>? entries, Guid probeId)
        {
            return entries is null ? (false, 0) : (entries.Any(entry => entry.Id == probeId), entries.Count);
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (condition() == false)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(150), stop.Token);
                }

                return true;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                return false;
            }
        }

        /// <summary>Reads one event; cancellation (per-window or harness shutdown) yields the default.</summary>
        private static async Task<T?> NextAsync<T>(EventSubscription<T> subscription, CancellationToken token)
            where T : ClientEvent
        {
            await using var reader = subscription.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                return await reader.MoveNextAsync() ? reader.Current : default;
            }
            catch (OperationCanceledException)
            {
                return default;
            }
        }

        /// <summary>
        /// Waits for the first of the three startup mute-list answers, then cancels and joins the losing
        /// reads so no stale enumerator can consume a later session's event.
        /// </summary>
        private static async Task<MuteLoadBranch> WaitForBranchAsync(
            EventSubscription<MuteListCachePreferredEvent> preferred,
            EventSubscription<MuteListUpdateAvailableEvent> update,
            EventSubscription<MuteListClearedEvent> cleared,
            TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var waiters = new List<Task<MuteLoadBranch>>
            {
                BranchAsync(NextAsync(preferred, stop.Token), MuteLoadBranch.CachePreferred),
                BranchAsync(NextAsync(update, stop.Token), MuteLoadBranch.FileOffered),
                BranchAsync(NextAsync(cleared, stop.Token), MuteLoadBranch.ServerEmpty),
            };
            while (waiters.Count > 0)
            {
                var done = await Task.WhenAny(waiters);
                waiters.RemoveAll(waiter => waiter == done);
                var result = await done;
                if (result != MuteLoadBranch.None)
                {
                    stop.Cancel();
                    await Task.WhenAll(waiters);
                    token.ThrowIfCancellationRequested();
                    return result;
                }
            }

            token.ThrowIfCancellationRequested();
            return MuteLoadBranch.None;
        }

        private static async Task<MuteLoadBranch> BranchAsync<T>(Task<T?> read, MuteLoadBranch branch)
            where T : ClientEvent
        {
            var item = await read;
            return item is null ? MuteLoadBranch.None : branch;
        }

        private static async Task<IReadOnlyList<ObjectMuteEntry>?> WaitForEntriesAsync<T>(
            EventSubscription<T> subscription, TimeSpan window, CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var item = await NextAsync(subscription, stop.Token);
            token.ThrowIfCancellationRequested();
            return item switch
            {
                MuteListCacheLoadedEvent loaded => loaded.Entries,
                MuteListDownloadedEvent fetched => fetched.Entries,
                _ => null,
            };
        }
    }
}
