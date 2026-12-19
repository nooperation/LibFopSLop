using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// AS1: AgentUpdate AU_FLAGS_HIDETITLE (llviewermessage.cpp:3270-3274). Bot A activates a group with a title, bot B
    /// must see A's Title name-value, A sets the hide flag and B must see the Title go away, then A clears the flag and B
    /// must see it come back. A's previously active group is restored afterwards.
    /// </summary>
    internal static class AgentHideTitleChecks
    {
        public static async Task RunAsync(SecondLifeClient titled, SecondLifeClient observer, CancellationToken token)
        {
            var self = titled.Avatar.Id;
            var previousGroup = titled.Groups.ActiveGroup?.GroupId ?? Guid.Empty;
            string? chosenTitle = null;
            Guid chosenGroup = Guid.Empty;
            for (var attempt = 0; attempt < 20 && titled.Groups.Memberships.Count == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }

            foreach (var membership in titled.Groups.Memberships)
            {
                var titles = await titled.Groups.GetTitlesAsync(membership.GroupId, token);
                if (titles.FirstOrDefault(title => string.IsNullOrWhiteSpace(title.Title) == false) is { } candidate)
                {
                    await titled.Groups.SelectTitleAsync(membership.GroupId, candidate.RoleId, token);
                    await titled.Groups.ActivateAsync(membership.GroupId, token);
                    chosenGroup = membership.GroupId;
                    chosenTitle = candidate.Title;
                    break;
                }
            }

            if (chosenTitle is null)
            {
                throw new LiveCheckException("HideTitleNoTitledGroup");
            }

            try
            {
                await titled.Movement.SetHideGroupTitleAsync(false, token);
                await NudgeAsync(titled, token);
                var shown = await WaitForTitleAsync(observer, self, title => string.IsNullOrEmpty(title) == false, token);
                if (shown is null)
                {
                    observer.Avatar.TryGetNameValues(self, out var seen);
                    var observed = observer.Objects.GetObserved().Where(snapshot => snapshot.Pcode == 47).Select(snapshot => new { snapshot.Id, snapshot.RegionHandle, names = snapshot.NameValues?.Keys.ToArray() }).ToArray();
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "agent-hide-title",
                        code = "InitialValues",
                        title = chosenTitle,
                        self,
                        seen,
                        titledAt = titled.Avatar.Location?.ToString(),
                        observerAt = observer.Avatar.Location?.ToString(),
                        observed,
                    }));
                    throw new LiveCheckException("HideTitleInitialTitleNotSeen");
                }

                await titled.Movement.SetEditingAsync(true, token);
                await titled.Movement.SetHideGroupTitleAsync(true, token);
                await NudgeAsync(titled, token);
                var hidden = await WaitForTitleAsync(observer, self, string.IsNullOrEmpty, token)
                    ?? throw new LiveCheckException("HideTitleStillShownToPeer");

                await titled.Movement.SetHideGroupTitleAsync(false, token);
                await titled.Movement.SetEditingAsync(false, token);
                await NudgeAsync(titled, token);
                var restored = await WaitForTitleAsync(observer, self, title => string.IsNullOrEmpty(title) == false, token)
                    ?? throw new LiveCheckException("HideTitleNotRestoredForPeer");

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-hide-title",
                    code = "Verified",
                    title = chosenTitle,
                    shown = shown.Value.Title,
                    shownAfterMs = shown.Value.Milliseconds,
                    hiddenTitle = hidden.Title,
                    hiddenAfterMs = hidden.Milliseconds,
                    restored = restored.Title,
                    restoredAfterMs = restored.Milliseconds,
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await titled.Movement.SetHideGroupTitleAsync(false, cleanup.Token);
                if (previousGroup != chosenGroup)
                {
                    await titled.Groups.ActivateAsync(previousGroup, cleanup.Token);
                }
            }
        }

        /// <summary>A short strafe forces a full avatar update carrying the name-values, as the title GUI check does.</summary>
        private static async Task NudgeAsync(SecondLifeClient client, CancellationToken token)
        {
            await client.Movement.SetInputAsync(MovementControls.StrafeRight, token);
            await Task.Delay(TimeSpan.FromSeconds(0.6), token);
            await client.Movement.StopAsync(token);
        }

        private static async Task<(string Title, long Milliseconds)?> WaitForTitleAsync(SecondLifeClient observer, Guid avatarId, Func<string, bool> accept, CancellationToken token)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (started.Elapsed < TimeSpan.FromSeconds(25))
            {
                var title = observer.Avatar.TryGetNameValues(avatarId, out var values) && values is not null
                    ? values.GetValueOrDefault("Title") ?? string.Empty
                    : null;
                if (title is not null && accept(title))
                {
                    return (title, started.ElapsedMilliseconds);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            }

            return null;
        }
    }
}
