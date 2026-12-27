using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Renaming several items and folders at once.</summary>
    public sealed partial class InventoryViewModel
    {
        /// <summary>Asks for the window that renames these rows.</summary>
        public event EventHandler<IReadOnlyList<InventoryTreeNodeViewModel>>? BulkRenameRequested;

        /// <summary>The selected rows when there are several and one of them at least can have another name.</summary>
        public bool CanRenameSeveral() => HasMultipleSelection && SelectionTargets().Any(BulkRename.CanRename);

        public void RequestBulkRename(IReadOnlyList<InventoryTreeNodeViewModel> rows)
        {
            if (rows.Any(BulkRename.CanRename))
            {
                BulkRenameRequested?.Invoke(this, BulkRename.InShownOrder(rows));
            }
        }

        /// <summary>Gives the rows their new names, one after the other, and stops at the first that fails.</summary>
        /// <returns>How many were renamed, and what went wrong.</returns>
        public async Task<(int Renamed, string? Error)> RenameSeveralAsync(IReadOnlyList<BulkRenameRow> rows, IProgress<int>? progress, CancellationToken token)
        {
            if (_owner.Client is not { } client)
            {
                return (0, "Sign in first.");
            }

            var renamed = 0;
            string? error = null;
            using var both = CancellationTokenSource.CreateLinkedTokenSource(token, _owner.SessionToken);
            foreach (var row in rows)
            {
                try
                {
                    both.Token.ThrowIfCancellationRequested();
                    if (row.Node.IsFolder)
                    {
                        await client.Inventory.RenameFolderAsync(row.Node.Id, row.NewName, both.Token).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Inventory.UpdateItemMetadataAsync(row.Node.TargetId, row.NewName, null, both.Token).ConfigureAwait(true);
                    }
                }
                catch (OperationCanceledException)
                {
                    error = "Stopped.";
                    break;
                }
                catch (Exception exception)
                {
                    error = $"{row.OldName}: {ErrorText.Describe(exception)}";
                    break;
                }

                row.Node.ApplyRename(row.NewName);
                renamed++;
                progress?.Report(renamed);
            }

            Status = $"Renamed {renamed:N0} of {rows.Count:N0}.{(error is null ? string.Empty : $" {error}")}";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("inventory-rename", Status, new { renamed, of = rows.Count, error });
            return (renamed, error);
        }
    }
}
