using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectMediaChecks
    {
        public static async Task RunAsync(SecondLifeClient client, Guid objectId, CancellationToken token)
        {
            var original = await client.Objects.GetMediaAsync(objectId, token);
            if (original.Faces.Count == 0)
            {
                throw new LiveCheckException("ObjectMediaReturnedNoFaces");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-media",
                code = "OriginalMediaRead",
                objectId,
                mediaVersion = original.Version,
                faces = original.Faces.Count,
                firstHomeUrl = original.Faces[0].HomeUrl,
                firstCurrentUrl = original.Faces[0].CurrentUrl,
            }));

            var edited = original.Faces.ToArray();
            var target = new ObjectMediaEntry
            {
                AltImageEnable = false,
                Controls = 0,
                HomeUrl = "https://secondlife.com/",
                CurrentUrl = "https://secondlife.com/",
                AutoLoop = false,
                AutoPlay = true,
                AutoScale = false,
                AutoZoom = false,
                FirstClickInteract = false,
                WidthPixels = 0,
                HeightPixels = 0,
                WhitelistEnable = true,
                Whitelist = Array.AsReadOnly(new[] { "secondlife.com" }),
                PermsInteract = 4,
                PermsControl = 4,
            };
            edited[0] = target;
            var updated = await client.Objects.SetMediaAsync(objectId, edited, token);
            if (updated.Faces.Count != original.Faces.Count
                || updated.Faces[0].HomeUrl != target.HomeUrl
                || updated.Faces[0].AutoPlay == false
                || updated.Faces[0].WhitelistEnable == false
                || updated.Faces[0].Whitelist.SequenceEqual(target.Whitelist) == false)
            {
                throw new LiveCheckException("ObjectMediaUpdateReadbackDidNotMatch");
            }

            var navigation = await client.Objects.NavigateMediaAsync(objectId, 0, "https://secondlife.com/", token);
            if (navigation.Outcome != ObjectMediaNavigateOutcome.Accepted)
            {
                throw new LiveCheckException("ObjectMediaNavigateNotAccepted:" + navigation.Outcome + ":" + navigation.ErrorCode);
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-media",
                code = "MediaUpdatedAndNavigated",
                mediaVersion = updated.Version,
                homeUrl = updated.Faces[0].HomeUrl,
                autoPlay = updated.Faces[0].AutoPlay,
                whitelist = updated.Faces[0].Whitelist,
                navigateOutcome = navigation.Outcome.ToString(),
            }));

            var restored = await client.Objects.SetMediaAsync(objectId, original.Faces, token);
            for (var index = 0; index < original.Faces.Count; index++)
            {
                var before = original.Faces[index];
                var after = restored.Faces[index];
                if (before.HomeUrl != after.HomeUrl
                    || before.CurrentUrl != after.CurrentUrl
                    || before.AutoPlay != after.AutoPlay
                    || before.AutoLoop != after.AutoLoop
                    || before.WhitelistEnable != after.WhitelistEnable
                    || before.Whitelist.SequenceEqual(after.Whitelist) == false)
                {
                    throw new LiveCheckException("ObjectMediaRestoreDidNotMatch");
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-media",
                code = "MediaRestored",
                mediaVersion = restored.Version,
                faces = restored.Faces.Count,
            }));
        }
    }
}
