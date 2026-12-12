using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the LibraryAPIv3 capability through the AIS COPY route: pick a small leaf folder from the Library
    /// skeleton, read it through LibraryAPIv3 GET, copy the folder into a personal probe folder with
    /// Inventory.CopyLibraryFolderAsync (copy_subfolders=false), then confirm AIS lists the new folder and its direct
    /// items. The probe folder is trashed afterwards.
    /// </summary>
    internal static class LibraryCopyChecks
    {
        private static readonly string[] PreferredNames = ["Eyes", "Head", "Hair", "Photo Album", "Sculpted"];

        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var library = client.Inventory.GetSkeleton(InventorySource.Library)
                ?? throw new LiveCheckException("LibrarySkeletonMissing");
            var parentIds = library.Folders.Select(folder => folder.ParentId).ToHashSet();
            var leaves = library.Folders
                .Where(folder => folder.Id != library.RootId && parentIds.Contains(folder.Id) == false)
                .OrderBy(folder => Array.IndexOf(PreferredNames, folder.Name) is var rank && rank >= 0 ? rank : PreferredNames.Length)
                .ThenBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (leaves.Length == 0)
            {
                throw new LiveCheckException("LibraryLeafFolderMissing");
            }

            InventoryFolder? source = null;
            IReadOnlyList<InventoryItem> sourceItems = Array.Empty<InventoryItem>();
            var smallestNonEmpty = int.MaxValue;
            foreach (var candidate in leaves.Take(16))
            {
                IReadOnlyList<InventoryItem> items;
                try
                {
                    items = (await client.Inventory.FetchFolderAsync(candidate.Id, InventorySource.Library, token)).Items;
                }
                catch (Exception error) when (error is GridException or InvalidOperationException or ArgumentException)
                {
                    continue;
                }

                if (items.Count is > 0 and <= 8)
                {
                    source = candidate;
                    sourceItems = items;
                    break;
                }

                if (items.Count > 0 && items.Count < smallestNonEmpty)
                {
                    smallestNonEmpty = items.Count;
                    source = candidate;
                    sourceItems = items;
                }
                else if (source is null)
                {
                    source = candidate;
                    sourceItems = items;
                }
            }

            if (source is null)
            {
                throw new LiveCheckException("LibraryLeafFolderMissing");
            }

            var skeleton = client.Inventory.GetSkeleton()
                ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var rootId = skeleton.RootId;
            var trashId = skeleton.Folders
                .FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == rootId)?.Id;
            var probe = await client.Inventory
                .CreateFolderAsync(rootId, $"LibFopSLop library copy {DateTimeOffset.UtcNow:HHmmss}", token);
            try
            {
                var copiedId = await client.Inventory
                    .CopyLibraryFolderAsync(source.Id, probe.Id, copySubfolders: false, token);
                if (copiedId == Guid.Empty || copiedId == source.Id)
                {
                    throw new LiveCheckException("LibraryCopyReturnedInvalidCategory");
                }

                Guid? listed = null;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    var probeContents = await client.Inventory.FetchFolderAsync(probe.Id, InventorySource.Personal, token);
                    listed = probeContents.Folders.FirstOrDefault(folder => folder.Id == copiedId && folder.Name == source.Name)?.Id;
                    if (listed is not null)
                    {
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                }

                if (listed is null)
                {
                    throw new LiveCheckException("CopiedLibraryFolderNotListed");
                }

                var copiedContents = await client.Inventory.FetchFolderAsync(copiedId, InventorySource.Personal, token);
                if (sourceItems.Count > 0 && copiedContents.Items.Count != sourceItems.Count)
                {
                    throw new LiveCheckException("CopiedLibraryFolderItemCountMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "library-copy",
                    code = "LibraryFolderCopiedThroughAis",
                    source = source.Id,
                    sourceName = source.Name,
                    sourceItems = sourceItems.Count,
                    copied = copiedId,
                    copiedItems = copiedContents.Items.Count,
                    recycled = copiedContents.Folder.PreferredType,
                }));
            }
            finally
            {
                if (trashId is not null)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        await client.Inventory.MoveFolderAsync(probe.Id, trashId.Value, stamp: false, cleanup.Token);
                    }
                    catch (Exception)
                    {
                        // Probe cleanup is best effort.
                    }
                }
            }
        }
    }
}
