using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A landmark in the Favorites folder.</summary>
    /// <param name="LinkId">The link in the folder when the landmark itself lies elsewhere.</param>
    public sealed record FavoritePlace(Guid ItemId, string Name, string Description, Guid LinkId = default);

    /// <summary>
    /// The landmarks of the inventory's Favorites folder, one click away (LLFavoritesBarCtrl::collectFavoriteItems and
    /// onButtonClick, llfavoritesbar.cpp:1135-1160,1333-1337): in World > Favourite places and the quick switcher. Listed by
    /// name; the official bar's own order is kept in a file of that viewer.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int FavoritesFolderType = 23;
        private const int MostStartPlaces = 30;
        // The region has more urgent things to send right after the sign-in
        private static readonly TimeSpan s_startPlacesDelay = TimeSpan.FromSeconds(15);
        private bool _favoritePlacesLoading;

        /// <summary>The places as last read; <see cref="RefreshFavoritePlacesAsync"/> reads them again.</summary>
        public IReadOnlyList<FavoritePlace> FavoritePlaces { get; private set; } = [];

        /// <summary>Whether the folder has been read since signing in.</summary>
        public bool HasReadFavoritePlaces { get; private set; }

        /// <summary>Reads the Favorites folder. False when it could not be read; the places known before stay.</summary>
        public async Task<bool> RefreshFavoritePlacesAsync()
        {
            if (Client is not { } client || _favoritePlacesLoading || FavoritesFolderId(client) is not { } folderId)
            {
                return false;
            }

            _favoritePlacesLoading = true;
            try
            {
                var contents = await client.Inventory.FetchFolderAsync(folderId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                if (ReferenceEquals(client, Client) == false)
                {
                    return false;
                }

                FavoritePlaces = CollectFavoritePlaces(contents);
                HasReadFavoritePlaces = true;
                OnPropertyChanged(nameof(FavoritePlaces));
                _ = RememberStartPlacesAsync(client, FavoritePlaces, _sessionLifetime.Token);
                return true;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("favorite-places", "The Favorites folder could not be read.", new { error = exception.GetType().Name, exception.Message });
                return false;
            }
            finally
            {
                _favoritePlacesLoading = false;
            }
        }

        /// <summary>
        /// Keeps the favourites with their addresses for the next sign-in form. A landmark never changes its place, so each is
        /// looked up once.
        /// </summary>
        private async Task RememberStartPlacesAsync(SecondLifeClient client, IReadOnlyList<FavoritePlace> favorites, CancellationToken token)
        {
            await Task.Delay(s_startPlacesDelay, token).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var directory = ViewerPaths.AccountDirectory(_settings.PathAccountName);
            if (_settings.RememberAccount == false)
            {
                StartPlaces.Forget(directory);
                return;
            }

            var before = StartPlaces.LoadFavorites(directory);
            var places = new List<StartPlace>();
            foreach (var favorite in favorites.Take(MostStartPlaces))
            {
                if (before.FirstOrDefault(place => place.LandmarkId == favorite.ItemId) is { } known)
                {
                    places.Add(known with { Name = favorite.Name });
                    continue;
                }

                try
                {
                    var target = await LandmarkService.ResolveAsync(client, favorite.ItemId, InventorySource.Personal, favorite.Name, token).ConfigureAwait(true);
                    places.Add(new StartPlace(
                        favorite.Name,
                        SlUrl.FormatLocation(target.RegionName, new System.Numerics.Vector3(target.LocalX, target.LocalY, target.LocalZ)),
                        favorite.ItemId));
                }
                catch (Exception exception)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    // Its region may be gone; the others are still worth keeping
                    DiagnosticsHub.Record("start-places", "A favourite landmark was not resolved.", new { favorite.Name, error = exception.Message });
                }
            }

            if (places.SequenceEqual(before) == false)
            {
                StartPlaces.SaveFavorites(directory, places);
            }

            DiagnosticsHub.Record("start-places", "Favourite places kept for the sign-in form.", new { favorites = favorites.Count, kept = places.Count });
        }

        /// <summary>The landmarks and links to landmarks of a folder, by name.</summary>
        internal static IReadOnlyList<FavoritePlace> CollectFavoritePlaces(InventoryContents contents)
        {
            var places = contents.Items
                .Where(static item => item.AssetType == LandmarkAssetType)
                .Select(static item => new FavoritePlace(item.Id, item.Name, item.Description))
                .Concat(contents.Links
                    .Where(static link => link.IsFolderLink == false && link.Item?.AssetType == LandmarkAssetType)
                    .Select(static link => new FavoritePlace(link.TargetId, link.Item!.Name, link.Item.Description, link.Id)));
            return places.DistinctBy(static place => place.ItemId).OrderBy(static place => place.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        /// <summary>Makes a landmark for where the avatar stands, in the Favorites folder.</summary>
        public async Task AddFavoritePlaceAsync()
        {
            if (Client is not { } client)
            {
                return;
            }

            if (await CreateLandmarkHereAsync(FavoritesFolderId(client)).ConfigureAwait(true) is { } item)
            {
                Announcer.Announce($"{item.Name} is saved in your favorites.", AnnouncementPriority.Polite);
                await RefreshFavoritePlacesAsync().ConfigureAwait(true);
            }
            else
            {
                Announcer.Announce(RlvHidesLocation ? "A restriction hides where you are." : "This place could not be saved.", AnnouncementPriority.Assertive);
            }
        }

        /// <summary>Gives the landmark another name.</summary>
        public Task RenameFavoritePlaceAsync(FavoritePlace place, string name) =>
            ChangeFavoritePlaceAsync(client => client.Inventory.UpdateItemMetadataAsync(place.ItemId, name, cancellationToken: _sessionLifetime.Token), "Renamed.");

        /// <summary>Puts the landmark into the Trash. One that lies elsewhere stays there: only its link goes.</summary>
        public Task RemoveFavoritePlaceAsync(FavoritePlace place) =>
            ChangeFavoritePlaceAsync(
                client => place.LinkId != Guid.Empty && FavoritesFolderId(client) is { } folder
                    ? client.Inventory.RemoveItemLinkAsync(folder, place.LinkId, _sessionLifetime.Token)
                    : client.Inventory.TrashItemAsync(place.ItemId, _sessionLifetime.Token),
                $"{place.Name} is no longer in your favorites.");

        private async Task ChangeFavoritePlaceAsync(Func<SecondLifeClient, Task> change, string done)
        {
            if (Client is not { } client)
            {
                return;
            }

            try
            {
                await change(client).ConfigureAwait(true);
                Announcer.Announce(done, AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive);
            }

            await RefreshFavoritePlacesAsync().ConfigureAwait(true);
        }

        /// <summary>Teleports by a landmark of the inventory (LLAgent::teleportViaLandmark).</summary>
        public async Task TeleportToLandmarkAsync(Guid itemId, InventorySource source, string name)
        {
            if (Client is not { } client)
            {
                return;
            }

            try
            {
                StopResidentPursuitForManualMovement();
                Announcer.Announce($"Teleporting to {name}…", AnnouncementPriority.Polite);
                var region = await LandmarkService.TeleportAsync(client, itemId, source, _sessionLifetime.Token).ConfigureAwait(true);
                Announcer.Announce($"Arrived in {RlvLocationText(region)}.", AnnouncementPriority.Polite);
            }
            catch (RemoteTeleportException exception) when (exception.Code == RemoteTeleportException.Cancelled)
            {
                // The user called it off, and the viewer has said so
            }
            catch (Exception exception)
            {
                StatusDetail = $"The landmark teleport failed: {ErrorText.Describe(exception)}";
                Announcer.Announce(StatusDetail, AnnouncementPriority.Assertive);
            }
        }

        private static Guid? FavoritesFolderId(SecondLifeClient client)
        {
            return client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(static folder => folder.PreferredType == FavoritesFolderType)?.Id;
        }

        private void ForgetFavoritePlaces()
        {
            FavoritePlaces = [];
            HasReadFavoritePlaces = false;
        }
    }
}
