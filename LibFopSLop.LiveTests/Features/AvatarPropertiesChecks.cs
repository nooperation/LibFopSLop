using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AvatarPropertiesChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            if (owner.Avatar.Location is not { } location)
            {
                throw new LiveCheckException("AvatarLocationUnknown");
            }

            var ownerClassifieds = await owner.Avatar.GetClassifiedsAsync(owner.Avatar.Id, token);
            var observerClassifieds = await observer.Avatar.GetClassifiedsAsync(owner.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "avatar-properties",
                code = "ClassifiedsListRead",
                ownClassifieds = ownerClassifieds.Count,
                peerReadClassifieds = observerClassifieds.Count,
            }));

            foreach (var summary in observerClassifieds)
            {
                if (string.IsNullOrWhiteSpace(summary.Name) == true)
                {
                    throw new LiveCheckException("ClassifiedReplyReturnedAnEmptyName");
                }

                var detail = await observer.Avatar.GetClassifiedAsync(summary.ClassifiedId, token);
                if (detail.ClassifiedId != summary.ClassifiedId || detail.Name != summary.Name)
                {
                    throw new LiveCheckException("ClassifiedDetailDisagreedWithTheListReply");
                }

                if (detail.CreatorId != owner.Avatar.Id)
                {
                    throw new LiveCheckException("ClassifiedDetailReportedAnotherCreator");
                }
            }

            var nonce = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var draft = new AvatarPickDraft($"LibFopSLop pick {nonce}", $"Created by LibFopSLop {nonce}\r\nSecond line",
                Guid.Empty, location.GlobalX, location.GlobalY, location.GlobalZ);
            var created = await owner.Avatar.SavePickAsync(draft, cancellationToken: token);
            try
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "avatar-properties",
                    code = "PickReadback",
                    pickId = created.PickId,
                    creator = created.CreatorId,
                    name = created.Name,
                    description = created.Description,
                    enabled = created.Enabled,
                    parcel = created.ParcelId,
                    simName = created.SimName,
                    sortOrder = created.SortOrder,
                    position = new[] { created.PositionX, created.PositionY, created.PositionZ },
                }));

                if (created.CreatorId != owner.Avatar.Id || created.Name != draft.Name
                    || created.Description.Replace("\r\n", "\n") != draft.Description.Replace("\r\n", "\n"))
                {
                    throw new LiveCheckException("CreatedPickReadbackDidNotMatchTheDraft");
                }

                if (created.Enabled == false)
                {
                    throw new LiveCheckException("CreatedPickReadbackIsDisabled");
                }

                if (Math.Abs(created.PositionX - draft.PositionX) > 0.5 || Math.Abs(created.PositionY - draft.PositionY) > 0.5
                    || Math.Abs(created.PositionZ - draft.PositionZ) > 0.5)
                {
                    throw new LiveCheckException("CreatedPickPositionMoved");
                }

                if (created.ParcelId == Guid.Empty)
                {
                    throw new LiveCheckException("CreatedPickHasNoParcel");
                }

                var peerRead = await observer.Avatar.GetPickAsync(owner.Avatar.Id, created.PickId, token);
                if (peerRead.PickId != created.PickId || peerRead.Name != draft.Name)
                {
                    throw new LiveCheckException("PeerPickReadbackDidNotMatch");
                }

                var edited = await owner.Avatar.SavePickAsync(draft with { Name = $"{draft.Name} edited" }, created.PickId, token);
                if (edited.Name != $"{draft.Name} edited" || edited.Description.Replace("\r\n", "\n") != draft.Description.Replace("\r\n", "\n"))
                {
                    throw new LiveCheckException("EditedPickReadbackDidNotMatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "avatar-properties",
                    code = "PickCreatedAndEditedWithReadback",
                    pickId = created.PickId,
                    parcel = created.ParcelId,
                    simName = created.SimName,
                    sortOrder = created.SortOrder,
                }));
            }
            finally
            {
                await owner.Avatar.DeletePickAsync(created.PickId, token);
            }

            try
            {
                await owner.Avatar.GetPickAsync(owner.Avatar.Id, created.PickId, token);
            }
            catch (AvatarPropertiesException error) when (error.Code == "AvatarPickInfoTimeout")
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "avatar-properties",
                    code = "PickDeletedAndNoLongerReadable",
                    pickId = created.PickId,
                }));
                return;
            }

            throw new LiveCheckException("DeletedPickRemainedReadable");
        }
    }
}
