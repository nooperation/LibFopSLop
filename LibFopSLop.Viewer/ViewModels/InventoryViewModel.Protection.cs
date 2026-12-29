using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Folders the user protects: they, what is in them and the folders around them cannot be moved or deleted here. New things
    /// can still be put in. Kept on this computer, so other viewers know nothing of it.
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        private List<Guid> ProtectedFolders => _owner.Settings.ProtectedFolders;

        public bool IsProtectedFolder(InventoryTreeNodeViewModel node) =>
            node is { IsFolder: true, IsFolderLink: false } && ProtectedFolders.Contains(node.Id);

        /// <summary>A plain folder of the user's own, outside Trash. System folders cannot be moved or deleted anyway.</summary>
        public static bool CanProtectFolder(InventoryTreeNodeViewModel? node) =>
            node is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsRoot: false, IsInTrash: false };

        /// <summary>Whether protection keeps this row where it is. What is in Trash already is not kept.</summary>
        public static bool IsKeptInPlace(InventoryTreeNodeViewModel node)
        {
            return node.Owner is { } owner && TouchesProtected(node, owner.ProtectedFolders, owner.FindFolder);
        }

        /// <summary>Whether the row is a folder in <paramref name="kept"/>, is somewhere below one, or is a folder above one.</summary>
        internal static bool TouchesProtected(InventoryTreeNodeViewModel node, IReadOnlyCollection<Guid> kept, Func<Guid, InventoryTreeNodeViewModel?> find)
        {
            if (kept.Count == 0 || node.IsInTrash)
            {
                return false;
            }

            var isFolder = node.IsFolder && node.IsFolderLink == false;
            for (var folder = isFolder ? node : node.ParentFolder; folder is not null; folder = folder.ParentFolder)
            {
                if (kept.Contains(folder.Id))
                {
                    return true;
                }
            }

            return isFolder && kept.Any(id => find(id) is { IsInTrash: false } folder && IsFolderAtOrBelow(folder, node.Id));
        }

        public void SetFolderProtected(InventoryTreeNodeViewModel node, bool protect)
        {
            if (CanProtectFolder(node) == false || IsProtectedFolder(node) == protect)
            {
                return;
            }

            if (protect)
            {
                ProtectedFolders.Add(node.Id);
            }
            else
            {
                ProtectedFolders.Remove(node.Id);
            }

            _owner.Settings.Save();
            if (_cutNodes.Any(IsKeptInPlace))
            {
                _cutNodes = [];
                RaiseClipboardCommands();
            }

            node.NotifyProtectionChanged();
            RaiseNodeCommands();
            Status = protect ? $"{node.Name} is protected: it and its contents cannot be moved or deleted." : $"{node.Name} is no longer protected.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("inventory-protection", Status, new { node.Id, protect });
        }
    }
}
