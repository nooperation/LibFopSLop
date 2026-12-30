using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One saved outfit. Its picture is held only while the row is on screen.</summary>
    public sealed class OutfitRowViewModel(InventoryFolder folder, bool isWorn, Func<Guid, CancellationToken, Task<Bitmap?>> loadPicture) : ObservableObject
    {
        private Bitmap? _picture;
        private CancellationTokenSource? _loading;

        public InventoryFolder Folder { get; } = folder;
        public Guid Id => Folder.Id;
        public string Name => Folder.Name;
        public bool IsWorn { get; } = isWorn;
        public bool IsFavorite => Folder.Favorite;
        public string AccessibleName => $"{Name}{(IsWorn ? ", wearing now" : string.Empty)}{(IsFavorite ? ", favourite" : string.Empty)}";

        public Bitmap? Picture
        {
            get => _picture;
            private set
            {
                if (SetProperty(ref _picture, value))
                {
                    OnPropertyChanged(nameof(HasNoPicture));
                }
            }
        }

        public bool HasNoPicture => _picture is null;

        public async Task ShowPictureAsync()
        {
            if (_loading is not null || Folder.ThumbnailId is not { } id || id == Guid.Empty)
            {
                return;
            }

            var loading = new CancellationTokenSource();
            _loading = loading;
            Bitmap? picture = null;
            try
            {
                picture = await loadPicture(id, loading.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidDataException or LibFopSLop.Protocol.Http.GridException)
            {
                // The row keeps its hanger.
            }

            if (ReferenceEquals(_loading, loading) && loading.IsCancellationRequested == false)
            {
                Picture = picture;
            }
        }

        public void DropPicture()
        {
            _loading?.Cancel();
            _loading = null;
            Picture = null;
        }
    }

    /// <summary>The Outfits window: the saved outfits with their pictures, and what menu_gallery_outfit_tab.xml offers for them.</summary>
    public sealed class OutfitsViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private string _filter = string.Empty;
        private string _status = "Reading your outfits…";
        private OutfitRowViewModel? _selected;
        private Guid _wornOutfit;
        private bool _isBusy;

        public OutfitsViewModel(MainViewModel owner)
        {
            _owner = owner;
            owner.InventoryFoldersChanged += OnInventoryFoldersChanged;
            owner.CurrentOutfitChanged += OnCurrentOutfitChanged;
        }

        public ObservableCollection<OutfitRowViewModel> Outfits { get; } = [];

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value))
                {
                    Refresh();
                }
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public OutfitRowViewModel? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value))
                {
                    NotifyActions();
                }
            }
        }

        public bool HasSelection => _selected is not null;
        public bool CanChange => _isBusy == false && _owner.IsConnected;
        public bool CanUseSelected => HasSelection && CanChange;

        /// <summary>Saving over an outfit needs one that is worn; the changed clothes go into that one.</summary>
        public bool CanSave => CanChange && WornName is not null;

        public string SaveText => WornName is { } name ? $"Save changes to “{name}”" : "Save changes to the worn outfit";
        public string FavoriteText => _selected?.IsFavorite == true ? "Remove from favourites" : "Add to favourites";

        private string? WornName { get; set; }

        /// <summary>Reads My Outfits, which brings the pictures and favourite flags, and what is worn.</summary>
        public Task LoadAsync() => RunAsync(async client =>
        {
            if (client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(static folder => folder.PreferredType == MainViewModel.MyOutfitsFolderType) is { } container)
            {
                await client.Inventory.FetchFolderAsync(container.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
            }

            _wornOutfit = OutfitList.WornOutfit(await client.Appearance.FetchCurrentOutfitAsync(_owner.SessionToken).ConfigureAwait(true));
            return null;
        });

        public Task WearAsync(OutfitRowViewModel outfit) => RunAsync(async client =>
        {
            // Replacing with an empty folder would take everything off
            var contents = await client.Inventory.FetchFolderAsync(outfit.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
            if (HoldsClothes(contents) == false)
            {
                return $"There is nothing to wear in {outfit.Name}.";
            }

            await client.Appearance.ApplyFolderAsync(outfit.Id, OutfitFolderMode.Replace, _owner.SessionToken).ConfigureAwait(true);
            return $"Wearing {outfit.Name}.";
        });

        /// <summary>Wears one of the outfits the list shows.</summary>
        public Task WearRandomAsync(bool preferFavorites) => RunAsync(async client =>
        {
            var all = OutfitList.Find(client.Inventory.GetSkeleton()?.Folders ?? []);
            var left = OutfitList.Arrange(all, _filter).ToList();
            while (OutfitList.Pick(left, all, _wornOutfit, preferFavorites, Random.Shared) is { } outfit)
            {
                var contents = await client.Inventory.FetchFolderAsync(outfit.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                if (HoldsClothes(contents))
                {
                    await client.Appearance.ApplyFolderAsync(outfit.Id, OutfitFolderMode.Replace, _owner.SessionToken).ConfigureAwait(true);
                    return $"Wearing {outfit.Name}.";
                }

                left.Remove(outfit);
            }

            return "There is no other outfit to wear.";
        });

        public Task UndoAsync() => RunAsync(async client =>
            MainViewModel.DescribeOutfitUndo(await client.Appearance.UndoOutfitChangeAsync(_owner.SessionToken).ConfigureAwait(true)));

        public Task AddAsync(OutfitRowViewModel outfit) => RunAsync(async client =>
        {
            await client.Appearance.ApplyFolderAsync(outfit.Id, OutfitFolderMode.Add, _owner.SessionToken).ConfigureAwait(true);
            return $"Put on what is in {outfit.Name}.";
        });

        public Task TakeOffAsync(OutfitRowViewModel outfit) => RunAsync(async client =>
        {
            var result = await client.Appearance.TakeOffFolderAsync(outfit.Id, _owner.SessionToken).ConfigureAwait(true);
            return result.LinksChanged ? $"Took off what is in {outfit.Name}." : $"You are not wearing anything of {outfit.Name}.";
        });

        public Task SaveAsync() => RunAsync(async client =>
        {
            var saved = await client.Appearance.SaveCurrentOutfitAsync(_owner.SessionToken).ConfigureAwait(true);
            return $"Saved what you wear in {saved.SavedOutfit.Folder.Name}.";
        });

        public Task SaveAsAsync(string name) => RunAsync(async client =>
        {
            var saved = await client.Appearance.SaveCurrentOutfitAsAsync(name, _owner.SessionToken).ConfigureAwait(true);
            _wornOutfit = saved.SavedOutfit.Folder.Id;
            return $"Saved the outfit {saved.SavedOutfit.Folder.Name}.";
        });

        public Task RenameAsync(OutfitRowViewModel outfit, string name) => RunAsync(async client =>
        {
            var renamed = await client.Inventory.RenameFolderAsync(outfit.Id, name, _owner.SessionToken).ConfigureAwait(true);
            return $"{outfit.Name} is now called {renamed.Name}.";
        });

        public Task ToggleFavoriteAsync(OutfitRowViewModel outfit) => RunAsync(async client =>
        {
            var changed = await client.Inventory.UpdateFolderFavoriteAsync(outfit.Id, outfit.IsFavorite == false, _owner.SessionToken).ConfigureAwait(true);
            return changed.Favorite ? $"{outfit.Name} is a favourite now." : $"{outfit.Name} is no longer a favourite.";
        });

        /// <summary>Moves the outfit to Trash. The clothes are links there, so nothing worn or owned is lost.</summary>
        public Task TrashAsync(OutfitRowViewModel outfit) => RunAsync(async client =>
        {
            var skeleton = client.Inventory.GetSkeleton();
            var trash = skeleton?.Folders.FirstOrDefault(folder => folder.PreferredType == TrashFolderType && folder.ParentId == skeleton.RootId)
                ?? throw new InvalidOperationException("The inventory has no Trash folder.");
            await client.Inventory.MoveFolderAsync(outfit.Id, trash.Id, stamp: true, _owner.SessionToken).ConfigureAwait(true);
            return $"Moved the outfit {outfit.Name} to Trash.";
        });

        public void Dispose()
        {
            _owner.InventoryFoldersChanged -= OnInventoryFoldersChanged;
            _owner.CurrentOutfitChanged -= OnCurrentOutfitChanged;
            foreach (var row in Outfits)
            {
                row.DropPicture();
            }
        }

        private const int TrashFolderType = 14;

        private static bool HoldsClothes(InventoryContents contents) => contents.Items.Count > 0 || contents.Links.Any(static link => link.IsFolderLink == false);

        private void OnInventoryFoldersChanged(IReadOnlyCollection<Guid> folders) => Refresh();

        private void OnCurrentOutfitChanged(object? sender, InventoryContents outfit)
        {
            _wornOutfit = OutfitList.WornOutfit(outfit);
            Refresh();
        }

        private async Task RunAsync(Func<SecondLifeClient, Task<string?>> action)
        {
            if (_isBusy || _owner.Client is not { } client)
            {
                return;
            }

            _isBusy = true;
            NotifyActions();
            string? done = null;
            try
            {
                done = await action(client).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                done = ErrorText.Describe(exception);
            }

            _isBusy = false;
            Refresh();
            NotifyActions();
            if (done is not null)
            {
                Status = done;
                _owner.Announcer.Announce(done, AnnouncementPriority.Polite);
            }

            DiagnosticsHub.Record("outfits", done ?? Status, new { outfits = Outfits.Count, wornOutfit = _wornOutfit, selected = _selected?.Id });
        }

        private void Refresh()
        {
            var all = OutfitList.Find(_owner.Client?.Inventory.GetSkeleton()?.Folders ?? []);
            WornName = all.FirstOrDefault(outfit => outfit.Id == _wornOutfit)?.Name;
            var shown = Outfits.ToDictionary(static row => row.Id);
            var rows = new List<OutfitRowViewModel>();
            foreach (var outfit in OutfitList.Arrange(all, _filter))
            {
                var isWorn = outfit.Id == _wornOutfit;
                rows.Add(shown.TryGetValue(outfit.Id, out var row) && row.IsWorn == isWorn && row.Folder with { Version = outfit.Version } == outfit
                    ? row
                    : new OutfitRowViewModel(outfit, isWorn, _owner.LoadTextureThumbnailAsync));
            }

            var selected = _selected?.Id;
            CollectionSync.Apply(Outfits, rows);
            Selected = rows.FirstOrDefault(row => row.Id == selected);
            Status = all.Count == 0
                ? "You have no saved outfits yet. “Save as new…” keeps what you are wearing now."
                : rows.Count == all.Count ? $"{all.Count} {(all.Count == 1 ? "outfit" : "outfits")}." : $"{rows.Count} of {all.Count} outfits.";
            NotifyActions();
        }

        private void NotifyActions()
        {
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(CanChange));
            OnPropertyChanged(nameof(CanUseSelected));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(SaveText));
            OnPropertyChanged(nameof(FavoriteText));
        }
    }
}
