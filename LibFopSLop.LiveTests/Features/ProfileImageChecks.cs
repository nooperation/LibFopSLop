using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ProfileImageChecks
    {
        // A 32x32 solid JPEG 2000 codestream generated locally for this check; no grid asset or viewer source is used.
        private const string Jpeg2000Fixture = "/0//UQAvAAAAAAAgAAAAIAAAAAAAAAAAAAABAAAAAQAAAAAAAAAAAAADBwEBBwEBBwEB/1IADAAAAAEABgICAAD/XAApIn8gfuB+4H6gdvB28HbAbwBvAG7gZ1BnUGdoUAVQBVBHV9NX01di/2QAEQABTGF2YzYxLjE5LjEwMP+QAAoAAAAAADIAAf+Tz/wADAXof8P5AwWEv8P5AgB0AAAAAAAAAAAAAAAAAAAAAAAA/9k=";

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var original = await owner.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "profile-image",
                code = "OriginalProfileImageObserved",
                present = original.ImageId is not null,
            }));

            ResidentProfile uploaded;
            try
            {
                uploaded = await owner.Avatar.UploadProfileImageAsync(Convert.FromBase64String(Jpeg2000Fixture), ProfileImageKind.SecondLife, token);
            }
            catch (ProfileImageUploadException error)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "profile-image",
                    code = "UploaderRejected",
                    errorCode = error.Code,
                    detail = error.Detail,
                }));
                throw new LiveCheckException("ProfileImageUploadRejected");
            }

            if (uploaded.ImageId is not { } assetId)
            {
                throw new LiveCheckException("ProfileImageUploadReturnedNoImage");
            }

            if (assetId == original.ImageId)
            {
                throw new LiveCheckException("ProfileImageUploadKeptThePreviousAsset");
            }

            var observed = await observer.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            if (observed.ImageId != assetId)
            {
                throw new LiveCheckException("PeerDidNotObserveUploadedProfileImage");
            }

            var restored = original.ImageId is { } previous
                ? await owner.Avatar.SetProfileImageAsync(previous, ProfileImageKind.SecondLife, token)
                : await owner.Avatar.RemoveProfileImageAsync(ProfileImageKind.SecondLife, token);
            var observedRestore = await observer.Avatar.GetProfileAsync(owner.Avatar.Id, token);
            if (restored.ImageId != original.ImageId || observedRestore.ImageId != original.ImageId)
            {
                throw new LiveCheckException("ProfileImageRestoreNotObserved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "profile-image",
                code = "UploadedAssetObservedByPeerAndPreviousSelectionRestored",
                uploadedAsset = assetId,
                previousAssetRestored = original.ImageId is not null,
                peerObservedUpload = observed.ImageId is not null,
            }));
        }
    }
}
