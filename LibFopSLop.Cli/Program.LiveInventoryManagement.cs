using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private const int SmokeTrashFolderType = 14;
        private const string InventoryManagementSmoke = "inventory-management";
        private static readonly Guid s_libraryTorch = new("3dc281f9-5d7f-9b0f-b65c-0786b4e6c924");

        private static async Task<int> VerifyInventoryManagementAsync(SmokeClientProfile profile, CancellationToken token)
        {
            if (string.Equals(NormalizeChatAccount(profile.Username), "badcoder Resident", StringComparison.OrdinalIgnoreCase) == false)
            {
                WriteSmokeEvent(InventoryManagementSmoke, "InventoryManagementRequiresBadcoder");
                return 2;
            }

            await using var client = new SecondLifeClient(receiveNearbyChat: false);
            InventoryFolder? fixture = null;
            var stage = "Login";
            var passed = false;
            var cleaned = true;
            var logout = LogoutOutcome.NotConnected;
            try
            {
                await client.ConnectAsync(profile.Username, profile.Credential, profile.Location ?? "last", token);

                stage = "TrashPreflight";
                var skeleton = client.Inventory.GetSkeleton() ?? throw new InvalidOperationException("Missing inventory skeleton.");
                var trashFolders = skeleton.Folders
                    .Where(folder => folder.PreferredType == SmokeTrashFolderType && folder.ParentId == skeleton.RootId)
                    .Take(2)
                    .ToArray();
                if (trashFolders is not [{ Id: var trashId }] || trashId == Guid.Empty)
                {
                    WriteSmokeEvent(InventoryManagementSmoke, "TrashFolderMissingOrAmbiguous");
                    return 1;
                }

                var trash = await client.Inventory.FetchFolderAsync(trashId, cancellationToken: token);
                if (ContainsFixtureItemsOnly(trash, []) == false)
                {
                    WriteSmokeEvent(InventoryManagementSmoke, "PreexistingTrashWillBePurged", count: trash.Folders.Count + trash.Items.Count + trash.Links.Count);
                }

                stage = "FixtureFolder";
                fixture = await client.Inventory.CreateFolderAsync(skeleton.RootId, $"LibFopSLop inventory smoke {Guid.NewGuid():N}", token);
                WriteSmokeEvent(InventoryManagementSmoke, "FixtureFolderCreated");

                stage = "LibraryCopy";
                var libraryCopy = await client.Inventory.CopyItemAsync(s_libraryTorch, fixture.Id, InventorySource.Library, token);
                RequireInventorySmoke(libraryCopy.Id != s_libraryTorch && libraryCopy.ParentId == fixture.Id, "LibraryCopyReadbackMismatch");
                WriteSmokeEvent(InventoryManagementSmoke, "LibraryCopyVerified");

                stage = "PersonalCopy";
                var personalCopy = await client.Inventory.CopyItemAsync(libraryCopy.Id, fixture.Id, cancellationToken: token);
                RequireInventorySmoke(personalCopy.Id != libraryCopy.Id && personalCopy.Id != s_libraryTorch && personalCopy.ParentId == fixture.Id, "PersonalCopyReadbackMismatch");
                WriteSmokeEvent(InventoryManagementSmoke, "PersonalCopyVerified");

                stage = "Metadata";
                const string editedName = "LibFopSLop smoke torch";
                const string editedDescription = "Inventory management smoke readback";
                await client.Inventory.UpdateItemMetadataAsync(personalCopy.Id, editedName, editedDescription, token);
                var details = await client.Inventory.FetchItemDetailsAsync(personalCopy.Id, cancellationToken: token);
                RequireInventorySmoke(details.Item.Id == personalCopy.Id && details.Item.ParentId == fixture.Id
                    && details.Item.Name == editedName && details.Item.Description == editedDescription, "MetadataReadbackMismatch");
                WriteSmokeEvent(InventoryManagementSmoke, "MetadataReadbackVerified");

                stage = "ItemLinks";
                var retainedLink = await VerifyInventorySmokeLinksAsync(client, fixture.Id, personalCopy.Id, token);

                stage = "LibraryWear";
                var wornCopy = await VerifyLibraryWearAsync(client, fixture.Id, libraryCopy.Id, personalCopy.Id, token);

                stage = "TrashAndRestore";
                var trashed = await client.Inventory.TrashItemAsync(personalCopy.Id, token);
                RequireInventorySmoke(trashed.Id == personalCopy.Id && trashed.ParentId == trashId, "TrashReadbackMismatch");
                var trashReadback = await client.Inventory.FetchFolderAsync(trashId, cancellationToken: token);
                RequireInventorySmoke(trashReadback.Items.Any(item => item.Id == personalCopy.Id), "TrashedItemMissingFromTrash");
                var restored = await client.Inventory.MoveItemAsync(personalCopy.Id, fixture.Id, token);
                RequireInventorySmoke(restored.Id == personalCopy.Id && restored.ParentId == fixture.Id, "RestoreReadbackMismatch");
                WriteSmokeEvent(InventoryManagementSmoke, "TrashAndRestoreVerified");

                stage = "Purge";
                await client.Inventory.TrashItemAsync(personalCopy.Id, token);
                await client.Inventory.TrashItemAsync(libraryCopy.Id, token);
                await client.Inventory.TrashItemAsync(wornCopy.Id, token);
                var trashBeforePurge = await client.Inventory.FetchFolderAsync(trashId, cancellationToken: token);
                var fixtureIds = new[] { personalCopy.Id, libraryCopy.Id, wornCopy.Id };
                RequireInventorySmoke(fixtureIds.All(id => trashBeforePurge.Items.Any(item => item.Id == id)), "PurgeFixturesMissingFromTrash");

                await client.Inventory.PurgeTrashAsync(token);
                var trashAfterPurge = await client.Inventory.FetchFolderAsync(trashId, cancellationToken: token);
                RequireInventorySmoke(ContainsFixtureItemsOnly(trashAfterPurge, []), "TrashNotEmptyAfterPurge");
                await RequirePurgedItemAsync(client, personalCopy.Id, token);
                WriteSmokeEvent(InventoryManagementSmoke, "PurgeVerified");

                stage = "PostPurgeLink";
                var afterPurge = await client.Inventory.FetchFolderAsync(fixture.Id, cancellationToken: token);
                var linkRemained = afterPurge.Links.Any(link => link.Id == retainedLink.Id && link.TargetId == personalCopy.Id);
                WriteSmokeEvent(InventoryManagementSmoke, linkRemained ? "LinkRemainedAfterTargetPurge" : "LinkNotVisibleAfterTargetPurge");
                passed = true;
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent(InventoryManagementSmoke, $"{stage}:{error.Code}", error.Stage);
            }
            catch (GridException error)
            {
                WriteSmokeEvent(InventoryManagementSmoke, $"{stage}:{error.Code}", httpStatus: error.HttpStatus);
            }
            catch (InventoryManagementSmokeException error)
            {
                WriteSmokeEvent(InventoryManagementSmoke, error.Message);
            }
            catch (InvalidOperationException)
            {
                WriteSmokeEvent(InventoryManagementSmoke, $"{stage}Stopped");
            }
            catch (TimeoutException)
            {
                WriteSmokeEvent(InventoryManagementSmoke, $"{stage}TimedOut");
            }
            finally
            {
                try
                {
                    if (fixture is not null)
                    {
                        cleaned = await CleanInventorySmokeFolderAsync(client, fixture.Id);
                    }
                }
                finally
                {
                    logout = await client.DisconnectAsync();
                    WriteSmokeEvent("logout", logout.ToString());
                }
            }

            return passed && cleaned && logout == LogoutOutcome.PeerConfirmed ? 0 : 1;
        }

        private static async Task RequirePurgedItemAsync(SecondLifeClient client, Guid itemId, CancellationToken token)
        {
            try
            {
                await client.Inventory.FetchItemDetailsAsync(itemId, cancellationToken: token);
            }
            catch (GridException error) when (error.HttpStatus == 404)
            {
                return;
            }

            throw new InventoryManagementSmokeException("PurgedItemStillFetchable");
        }

        private static bool ContainsFixtureItemsOnly(InventoryContents trash, Guid[] expected)
        {
            return trash.Folders.Count == 0 && trash.Links.Count == 0 && trash.Items.Count == expected.Length
                && expected.All(id => trash.Items.Any(item => item.Id == id && item.ParentId == trash.Folder.Id));
        }

        private static async Task<InventoryLink> VerifyInventorySmokeLinksAsync(SecondLifeClient client, Guid folderId, Guid itemId, CancellationToken token)
        {
            var link = await client.Inventory.CreateItemLinkAsync(folderId, itemId, token);
            RequireInventorySmoke(link.TargetId == itemId && link.ParentId == folderId, "CreatedLinkReadbackMismatch");
            WriteSmokeEvent(InventoryManagementSmoke, "LinkCreated");

            await client.Inventory.RemoveItemLinkAsync(folderId, link.Id, token);
            var afterDelete = await client.Inventory.FetchFolderAsync(folderId, cancellationToken: token);
            RequireInventorySmoke(afterDelete.Links.All(entry => entry.Id != link.Id) && afterDelete.Items.Any(item => item.Id == itemId), "DeletedLinkOrTargetReadbackMismatch");
            WriteSmokeEvent(InventoryManagementSmoke, "LinkDeletedTargetRetained");

            var retainedLink = await client.Inventory.CreateItemLinkAsync(folderId, itemId, token);
            RequireInventorySmoke(retainedLink.TargetId == itemId && retainedLink.ParentId == folderId, "RecreatedLinkReadbackMismatch");
            WriteSmokeEvent(InventoryManagementSmoke, "LinkRecreated");
            return retainedLink;
        }

        private static async Task<InventoryItem> VerifyLibraryWearAsync(SecondLifeClient client, Guid folderId, Guid libraryCopyId, Guid personalCopyId, CancellationToken token)
        {
            var (wornCopy, outfit) = await client.Appearance.WearLibraryItemAsync(s_libraryTorch, folderId, token);
            RequireInventorySmoke(wornCopy.Id != s_libraryTorch && wornCopy.Id != libraryCopyId && wornCopy.Id != personalCopyId
                && wornCopy.ParentId == folderId && outfit.LinksChanged, "LibraryWearCopyMismatch");

            var cof = await client.Appearance.FetchCurrentOutfitAsync(token);
            var links = cof.Links
                .Where(link => link.TargetId == wornCopy.Id && link.IsFolderLink == false)
                .Take(2)
                .ToArray();
            RequireInventorySmoke(links.Length == 1, "LibraryWearMissingOrAmbiguousOutfitLink");
            WriteSmokeEvent(InventoryManagementSmoke, "LibraryWearOutfitLinkReadBack");

            await client.Appearance.RemoveItemAsync(links[0].Id, token);
            var afterRemove = await client.Appearance.FetchCurrentOutfitAsync(token);
            RequireInventorySmoke(afterRemove.Links.All(link => link.TargetId != wornCopy.Id), "LibraryWearOutfitLinkStillPresent");
            WriteSmokeEvent(InventoryManagementSmoke, "LibraryWearRemoved");
            return wornCopy;
        }

        private static async Task<bool> CleanInventorySmokeFolderAsync(SecondLifeClient client, Guid folderId)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var token = timeout.Token;
            try
            {
                // Re-read the isolated folder because a mutation may have succeeded before its reply was lost.
                var remaining = await client.Inventory.FetchFolderAsync(folderId, cancellationToken: token);
                if (remaining.Items.Count > 0)
                {
                    var cof = await client.Appearance.FetchCurrentOutfitAsync(token);
                    foreach (var link in cof.Links.Where(link => remaining.Items.Any(item => item.Id == link.TargetId)))
                    {
                        await client.Appearance.RemoveItemAsync(link.Id, token);
                    }
                }

                foreach (var item in remaining.Items)
                {
                    await client.Inventory.TrashItemAsync(item.Id, token);
                }

                var afterTrash = await client.Inventory.FetchFolderAsync(folderId, cancellationToken: token);
                foreach (var link in afterTrash.Links)
                {
                    await client.Inventory.RemoveItemLinkAsync(folderId, link.Id, token);
                }

                WriteSmokeEvent(InventoryManagementSmoke, "FixtureFolderCleaned", count: remaining.Items.Count + remaining.Links.Count);
                return true;
            }
            catch (GridException error)
            {
                WriteSmokeEvent(InventoryManagementSmoke, $"Cleanup:{error.Code}", httpStatus: error.HttpStatus);
            }
            catch (InvalidOperationException)
            {
                WriteSmokeEvent(InventoryManagementSmoke, "CleanupStopped");
            }
            catch (TimeoutException)
            {
                WriteSmokeEvent(InventoryManagementSmoke, "CleanupTimedOut");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested == true)
            {
                WriteSmokeEvent(InventoryManagementSmoke, "CleanupTimedOut");
            }

            return false;
        }

        private static void RequireInventorySmoke(bool condition, string code)
        {
            if (condition == false)
            {
                throw new InventoryManagementSmokeException(code);
            }
        }

        private sealed class InventoryManagementSmokeException(string code) : Exception(code)
        {
        }
    }
}
