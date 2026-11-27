using System.Text;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ResidentProfileEditChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            await RunAsync(owner, observer, false, token);
        }

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, bool firstLife, CancellationToken token)
        {
            var baseline = await owner.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            var original = GetDescription(baseline, firstLife) ?? throw new LiveCheckException("ProfileDescriptionBaselineUnavailable");
            if (Encoding.UTF8.GetByteCount(original) > AvatarClient.MaximumProfileDescriptionBytes
                || original.Any(character => char.IsControl(character) == true && character is not ('\r' or '\n' or '\t')) == true)
            {
                throw new LiveCheckException("ProfileDescriptionBaselineCannotBeRestored");
            }

            var marker = $"LibFopSLop profile verification {Guid.NewGuid():N}";
            try
            {
                await SetDescriptionAsync(owner, marker, firstLife, token);
                await WaitForDescriptionAsync(observer, owner.Avatar.Id, marker, firstLife, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-profile-edit", firstLife, code = "DescriptionChangeObservedBySecondBot" }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var current = await owner.Avatar.GetProfileAsync(owner.Avatar.Id, cleanup.Token);
                var currentDescription = GetDescription(current, firstLife);
                if (currentDescription is null)
                {
                    throw new LiveCheckException("ProfileRestorationStateUnavailable");
                }
                if (currentDescription != original)
                {
                    if (currentDescription != marker)
                    {
                        throw new LiveCheckException("ProfileChangedConcurrentlyRestorationSkipped");
                    }

                    await SetDescriptionAsync(owner, original, firstLife, cleanup.Token);
                }

                await WaitForDescriptionAsync(observer, owner.Avatar.Id, original, firstLife, cleanup.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-profile-edit", firstLife, code = "OriginalDescriptionRestoredAndPeerConfirmed" }));
            }
        }

        private static string? GetDescription(ResidentProfile profile, bool firstLife)
        {
            return firstLife == true ? profile.FirstLifeAbout : profile.About;
        }

        private static Task<ResidentProfile> SetDescriptionAsync(SecondLifeClient owner, string text, bool firstLife, CancellationToken token)
        {
            return firstLife == true ? owner.Avatar.SetFirstLifeAboutAsync(text, token) : owner.Avatar.SetAboutAsync(text, token);
        }

        private static async Task WaitForDescriptionAsync(SecondLifeClient observer, Guid agentId, string expected, bool firstLife, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var profile = await observer.Avatar.GetProfileAsync(agentId, stop.Token);
                    if (GetDescription(profile, firstLife) == expected)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ProfileDescriptionObserverTimeout");
            }
        }
    }
}
