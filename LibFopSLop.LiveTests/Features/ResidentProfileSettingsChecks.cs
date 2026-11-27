using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ResidentProfileSettingsChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, ResidentProfileField field, CancellationToken token)
        {
            var baseline = await owner.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            var original = ReadSetting(baseline, field) ?? throw new LiveCheckException("ProfileSettingBaselineUnavailable");
            var changed = original == false;
            try
            {
                await SetSettingAsync(owner, field, changed, token);
                await WaitForSettingAsync(observer, owner.Avatar.Id, field, changed, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-profile-setting", field = field.ToString(), code = "SettingChangeObservedBySecondBot" }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var current = await owner.Avatar.GetProfileAsync(owner.Avatar.Id, cleanup.Token);
                var setting = ReadSetting(current, field) ?? throw new LiveCheckException("ProfileSettingRestorationStateUnavailable");
                if (setting != original)
                {
                    await SetSettingAsync(owner, field, original, cleanup.Token);
                }

                await WaitForSettingAsync(observer, owner.Avatar.Id, field, original, cleanup.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-profile-setting", field = field.ToString(), code = "OriginalSettingRestoredAndPeerConfirmed" }));
            }
        }

        private static bool? ReadSetting(ResidentProfile profile, ResidentProfileField field)
        {
            return field switch
            {
                ResidentProfileField.HideAge => profile.HideAge,
                ResidentProfileField.AllowPublish => profile.AllowPublish,
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }

        private static Task<ResidentProfile> SetSettingAsync(SecondLifeClient owner, ResidentProfileField field, bool value, CancellationToken token)
        {
            return field switch
            {
                ResidentProfileField.HideAge => owner.Avatar.SetHideAgeAsync(value, token),
                ResidentProfileField.AllowPublish => owner.Avatar.SetAllowPublishAsync(value, token),
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }

        private static async Task WaitForSettingAsync(SecondLifeClient observer, Guid agentId, ResidentProfileField field, bool expected, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var profile = await observer.Avatar.GetProfileAsync(agentId, stop.Token);
                    if (ReadSetting(profile, field) == expected)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ProfileSettingObserverTimeout");
            }
        }
    }
}
