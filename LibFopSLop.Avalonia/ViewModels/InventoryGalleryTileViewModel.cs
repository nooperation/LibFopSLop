using Avalonia.Media.Imaging;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// One tile of the single-folder inventory gallery (LLInventoryGalleryItem, llinventorygallery.cpp:2800-2960): the
    /// row's thumbnail, or its type glyph when it has none, with its name below. The thumbnail decodes only while the
    /// tile is on screen and is let go when it scrolls away (the UI texture cache keeps recent ones), so a large folder
    /// never decodes or holds every thumbnail.
    /// </summary>
    public sealed class InventoryGalleryTileViewModel : ObservableObject
    {
        /// <summary>LLInventoryGalleryItem's preview is 128 px.</summary>
        public const int ThumbnailSize = 128;

        private readonly Func<Guid, CancellationToken, Task<Bitmap?>> _loadThumbnail;
        private Bitmap? _thumbnail;
        private CancellationTokenSource? _loading;
        private Guid _shownThumbnailId;
        private int _screenReferences;
        private bool _isOnScreen;
        private bool _isSelected;

        public InventoryGalleryTileViewModel(InventoryTreeNodeViewModel node, Func<Guid, CancellationToken, Task<Bitmap?>> loadThumbnail)
        {
            Node = node;
            _loadThumbnail = loadThumbnail;
        }

        public InventoryTreeNodeViewModel Node { get; }

        /// <summary>The decoded thumbnail while the tile is on screen; null shows the type glyph.</summary>
        public Bitmap? Thumbnail
        {
            get => _thumbnail;
            private set
            {
                if (SetProperty(ref _thumbnail, value))
                {
                    OnPropertyChanged(nameof(ShowsGlyph));
                }
            }
        }

        /// <summary>The default image (getDefaultThumbnail): the row's glyph, until a thumbnail has decoded.</summary>
        public bool ShowsGlyph => _thumbnail is null;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>Thumbnails decoded for this tile (tests and diagnostics).</summary>
        public int Loads { get; private set; }

        /// <summary>
        /// A realized gallery row shows this tile. Counted, because a re-cut can prepare the new row before the old one
        /// is cleared. The first reference loads the thumbnail (once per id); the last one leaving cancels a pending load
        /// and drops the bitmap.
        /// </summary>
        public void AddScreenReference()
        {
            _screenReferences++;
            _isOnScreen = true;
            RefreshThumbnail();
        }

        public void RemoveScreenReference()
        {
            if (_screenReferences > 0 && --_screenReferences == 0)
            {
                Release();
            }
        }

        public bool IsOnScreen => _isOnScreen;

        /// <summary>Re-requests the thumbnail after the row's thumbnail id changed.</summary>
        public void RefreshThumbnail()
        {
            if (_isOnScreen == false)
            {
                return;
            }

            // Loaded, loading or failed for this id already: scrolling fires this often, so never refetch the same id.
            var id = Node.ThumbnailId ?? Guid.Empty;
            if (id == _shownThumbnailId)
            {
                return;
            }

            _loading?.Cancel();
            _loading = null;
            _shownThumbnailId = id;
            if (id == Guid.Empty)
            {
                Thumbnail = null;
                return;
            }

            var loading = new CancellationTokenSource();
            _loading = loading;
            _ = LoadAsync(id, loading);
        }

        /// <summary>Drops the bitmap and any pending load (scrolled away, or the view closed).</summary>
        public void Release()
        {
            _screenReferences = 0;
            _isOnScreen = false;
            _loading?.Cancel();
            _loading = null;
            _shownThumbnailId = Guid.Empty;
            Thumbnail = null;
        }

        private async Task LoadAsync(Guid id, CancellationTokenSource loading)
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await _loadThumbnail(id, loading.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or LibFopSLop.Protocol.Http.GridException)
            {
                bitmap = null;
            }

            if (ReferenceEquals(_loading, loading) == false || loading.IsCancellationRequested)
            {
                return;
            }

            _loading = null;
            Loads += bitmap is null ? 0 : 1;
            Thumbnail = bitmap;
        }
    }

    /// <summary>One row of the virtualized gallery: up to the view's column count of tiles.</summary>
    public sealed class InventoryGalleryRow(IReadOnlyList<InventoryGalleryTileViewModel> tiles)
    {
        public IReadOnlyList<InventoryGalleryTileViewModel> Tiles { get; } = tiles;
    }
}
