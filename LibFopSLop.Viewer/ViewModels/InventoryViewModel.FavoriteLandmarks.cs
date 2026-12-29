using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>"Move to Favorites" and "Move to Landmarks" for a landmark (menu_places_gear_landmark.xml, llpanellandmarks.cpp:867).</summary>
    public sealed partial class InventoryViewModel
    {
        /// <summary>Whether the landmark is in the Favorites folder, or in one inside it.</summary>
        internal static bool IsBelowFavorites(InventoryTreeNodeViewModel node)
        {
            for (var folder = node.ParentFolder; folder is not null; folder = folder.ParentFolder)
            {
                if (folder.PreferredType == FavoritesFolderType)
                {
                    return true;
                }
            }

            return false;
        }

        public async Task MoveLandmarkAsync(InventoryTreeNodeViewModel node, bool toFavorites)
        {
            var type = toFavorites ? FavoritesFolderType : LandmarksFolderType;
            var folder = Roots.Where(static root => root.Source == InventorySource.Personal).SelectMany(static root => root.Subfolders).FirstOrDefault(child => child.PreferredType == type);
            if (_owner.Client is not { } client || folder is null || node.IsLandmark == false || node.Source != InventorySource.Personal)
            {
                return;
            }

            try
            {
                await client.Inventory.MoveItemAsync(node.Id, folder.Id, _owner.SessionToken).ConfigureAwait(true);
                Status = toFavorites ? $"{node.Name} is one of your favourite places now." : $"Moved {node.Name} to Landmarks.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (node.ParentFolder is { } source)
                {
                    await ReloadFolderAsync(source).ConfigureAwait(true);
                }

                if (folder.IsLoaded)
                {
                    await ReloadFolderAsync(folder).ConfigureAwait(true);
                }

                await _owner.RefreshFavoritePlacesAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }
    }
}
