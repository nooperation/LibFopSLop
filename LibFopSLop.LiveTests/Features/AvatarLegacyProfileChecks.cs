using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AvatarLegacyProfileChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            // The viewer only sends AvatarPropertiesRequest when its AgentProfile capability is missing; the grid usually
            // serves the capability, so this check reports whether the legacy UDP reply exists at all.
            var target = observer.Avatar.Id;
            LegacyAvatarProfile? profile = null;
            string code;
            try
            {
                profile = await owner.Avatar.GetLegacyProfileAsync(target, token).WaitAsync(TimeSpan.FromSeconds(25), token);
                code = profile.AvatarId == target ? "LegacyProfileReceived" : "LegacyProfileWrongAvatar";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                code = error is ObjectException { Code: "LegacyProfileTimeout" } ? "LegacyProfileNotOffered" : "LegacyProfileFailed";
            }

            var groupsCount = -1;
            var groupsCode = "AvatarGroupsNotAnswered";
            try
            {
                var groups = await owner.Avatar.GetLegacyGroupsAsync(target, token).WaitAsync(TimeSpan.FromSeconds(25), token);
                groupsCount = groups.Groups.Count;
                groupsCode = "AvatarGroupsReceived";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                groupsCode = "AvatarGroupsNotAnswered";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "avatar-legacy-profile",
                code,
                target = target.ToString(),
                aboutLength = profile?.AboutText.Length,
                firstLifeLength = profile?.FirstLifeAboutText.Length,
                bornOn = profile?.BornOn,
                flags = profile?.Flags,
                hasProfileImage = profile?.ImageId != Guid.Empty,
                partner = profile?.PartnerId == Guid.Empty ? null : profile?.PartnerId.ToString(),
                groupsCode,
                groupsCount,
            }));
        }
    }
}
