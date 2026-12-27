using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Items that are in no folder, which no inventory window can show, are put into Lost And Found after signing in
    /// (LLInventoryModelBackgroundFetch::findLostItems, llstartup.cpp:2474).
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>The first moments after signing in have enough to load.</summary>
        private static readonly TimeSpan s_lostItemsDelay = TimeSpan.FromSeconds(20);

        /// <summary>Starts the search; called once at each sign-in.</summary>
        internal void BeginLostItemSearch()
        {
            if (_session.Client is { } client)
            {
                _ = RecoverLostItemsAsync(client, s_lostItemsDelay, _sessionLifetime.Token);
            }
        }

        /// <summary>How many were found, or null when it could not be asked.</summary>
        internal async Task<int?> RecoverLostItemsAsync(SecondLifeClient client, TimeSpan delay, CancellationToken token)
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(true);
                var items = await client.Inventory.RecoverLostItemsAsync(token).ConfigureAwait(true);
                DiagnosticsHub.Record("inventory", "Lost items looked for.", new { items.Count, ids = items.Select(static item => item.Id).Take(20) });
                if (items.Count == 0)
                {
                    return 0;
                }

                NoteChangedInventoryFolder(items[0].ParentId);
                var text = DescribeLostItems(items);
                Notifications.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "LostItemsFound", "Lost items found", text, string.Empty, TrueTime.UtcNow));
                AddSystemMessage(text, ChatMessageKind.Notice);
                return items.Count;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception error)
            {
                // Nothing is worse than before, and the next sign-in looks again
                DiagnosticsHub.Record("inventory", "Lost items could not be looked for.", new { code = error.GetType().Name, message = error.Message });
                return null;
            }
        }

        internal static string DescribeLostItems(IReadOnlyList<InventoryItem> items)
        {
            const int Named = 3;
            var names = string.Join(", ", items.Take(Named).Select(static item => $"\"{item.Name}\""));
            var others = items.Count - Named;
            return items.Count == 1
                ? $"An item of yours was in no inventory folder: {names}. It is now in Lost And Found."
                : $"{items.Count} items of yours were in no inventory folder: {names}{(others > 0 ? $" and {others} more" : string.Empty)}. They are now in Lost And Found.";
        }

        /// <summary>Reads a folder again whose contents this viewer changed without the grid telling.</summary>
        private void NoteChangedInventoryFolder(Guid folderId)
        {
            InventoryCache.MarkOutdated([folderId]);
            _changedInventoryFolders.Add(folderId);
            if (_inventoryChangePosted == false)
            {
                _inventoryChangePosted = true;
                DispatcherTimer.RunOnce(PublishInventoryChange, InventoryChangeDelay);
            }
        }
    }
}
