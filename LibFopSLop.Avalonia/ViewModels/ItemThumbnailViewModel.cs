using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One inventory object the change-thumbnail window edits.</summary>
    public readonly record struct ThumbnailTarget(Guid Id, bool IsFolder, string Name, Guid? ThumbnailId);

    /// <summary>
    /// The change-thumbnail floater for one personal inventory item or folder (LLFloaterChangeItemThumbnail,
    /// llfloaterchangeitemthumbnail.cpp). Upload from a file, use an inventory texture (scaled and re-uploaded when
    /// larger than 256 px), copy and paste the thumbnail id, or remove it.
    /// </summary>
    public sealed class ItemThumbnailViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private Guid? _thumbnailId;
        private Bitmap? _preview;
        private string _status = string.Empty;
        private bool _isBusy;

        /// <summary>Official limit on one editor's selection (ThumbnailSelectionTooLarge).</summary>
        public const int MaximumTargets = 50;

        private bool _multipleThumbnails;

        public ItemThumbnailViewModel(MainViewModel owner, Guid objectId, bool isFolder, string name, Guid? thumbnailId)
            : this(owner, [new ThumbnailTarget(objectId, isFolder, name, thumbnailId)])
        {
        }

        /// <summary>
        /// LLFloaterChangeItemThumbnail::onOpen with an array key: the first object leads; differing thumbnails show
        /// "multiple thumbnails" until one is applied to all of them.
        /// </summary>
        public ItemThumbnailViewModel(MainViewModel owner, IReadOnlyList<ThumbnailTarget> targets)
        {
            ArgumentNullException.ThrowIfNull(targets);
            if (targets.Count == 0 || targets.Count > MaximumTargets)
            {
                throw new ArgumentOutOfRangeException(nameof(targets), $"Choose between 1 and {MaximumTargets} items.");
            }

            _owner = owner;
            Targets = targets;
            var first = targets[0];
            ObjectId = first.Id;
            IsFolder = first.IsFolder;
            Name = targets.Count == 1 ? first.Name : $"{targets.Count} items";
            NamesTip = string.Join('\n', targets.Take(5).Select(target => target.Name)) + (targets.Count > 5 ? "\n…" : string.Empty);
            _thumbnailId = Normalize(first.ThumbnailId);
            _multipleThumbnails = targets.Any(target => Normalize(target.ThumbnailId) != _thumbnailId);
            _ = LoadPreviewAsync();
        }

        private static Guid? Normalize(Guid? id) => id is { } value && value != Guid.Empty ? value : null;

        public IReadOnlyList<ThumbnailTarget> Targets { get; }

        public Guid ObjectId { get; }

        public bool IsFolder { get; }

        public string Name { get; }

        /// <summary>The first five names, as the official name tooltip.</summary>
        public string NamesTip { get; }

        public bool IsMultiple => Targets.Count > 1;

        /// <summary>mMultipleThumbnails: the selection does not share one thumbnail.</summary>
        public bool MultipleThumbnails
        {
            get => _multipleThumbnails;
            private set
            {
                if (SetProperty(ref _multipleThumbnails, value))
                {
                    OnPropertyChanged(nameof(CanCopy));
                    OnPropertyChanged(nameof(CanRemove));
                }
            }
        }

        /// <summary>mCopyToClipboardBtn: a thumbnail that all targets share.</summary>
        public bool CanCopy => HasThumbnail && _multipleThumbnails == false;

        /// <summary>Remove is offered while any target has a thumbnail.</summary>
        public bool CanRemove => HasThumbnail || _multipleThumbnails;

        public Guid? ThumbnailId
        {
            get => _thumbnailId;
            private set
            {
                if (SetProperty(ref _thumbnailId, value))
                {
                    OnPropertyChanged(nameof(HasThumbnail));
                    OnPropertyChanged(nameof(CanCopy));
                    OnPropertyChanged(nameof(CanRemove));
                    OnPropertyChanged(nameof(ThumbnailText));
                    _ = LoadPreviewAsync();
                }
            }
        }

        public bool HasThumbnail => _thumbnailId is not null;

        public string ThumbnailText => _thumbnailId?.ToString() ?? "No thumbnail";

        /// <summary>The thumbnail decoded at up to 256 px.</summary>
        public Bitmap? Preview { get => _preview; private set => SetProperty(ref _preview, value); }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsIdle));
                }
            }
        }

        public bool IsIdle => _isBusy == false;

        /// <summary>onUploadLocal: encodes the file and uploads it; the upload binds the thumbnail to the object.</summary>
        public Task<bool> UploadFileAsync(string path) => RunAsync("Uploading thumbnail…", async (client, token) =>
        {
            var file = await File.ReadAllBytesAsync(path, token).ConfigureAwait(true);
            var codestream = await Task.Run(() => ThumbnailImageEncoding.EncodeFile(file), token).ConfigureAwait(true);
            return await UploadAsync(client, codestream, token).ConfigureAwait(true);
        });

        /// <summary>
        /// LLFloaterSimpleSnapshot::onSend: uploads a 256 x 256 render of the current view (createUploadFile with
        /// THUMBNAIL_SNAPSHOT_DIM_MAX/MIN, llfloatersimplesnapshot.cpp:447-456).
        /// </summary>
        public Task<bool> UploadSnapshotAsync(int width, int height, byte[] rgbaBottomUp) => RunAsync("Uploading snapshot…", async (client, token) =>
        {
            var codestream = await Task.Run(() =>
                ThumbnailImageEncoding.Encode(ThumbnailImageEncoding.OpaqueTopDown(rgbaBottomUp, width, height), width, height), token).ConfigureAwait(true);
            return await UploadAsync(client, codestream, token).ConfigureAwait(true);
        });

        /// <summary>onUseTexture/onPasteFromClipboard: applies an existing texture after assignAndValidateAsset's checks.</summary>
        public Task<bool> UseTextureAsync(Guid assetId) => RunAsync("Checking texture…", async (client, token) =>
        {
            if (assetId == Guid.Empty)
            {
                throw new InvalidOperationException("No texture was chosen.");
            }

            if (assetId == _thumbnailId && _multipleThumbnails == false)
            {
                return assetId;
            }

            var bytes = await _owner.Textures.GetTextureBytesAsync(client, assetId, token).ConfigureAwait(true)
                ?? throw new InvalidOperationException("The texture could not be downloaded.");
            if (Jpeg2000Decoder.TryReadInfo(bytes, out var info) == false)
            {
                throw new InvalidOperationException("The texture could not be read.");
            }

            switch (ThumbnailImageEncoding.ClassifyTexture(info.Width, info.Height))
            {
                case ThumbnailTextureFit.Direct:
                    await SetThumbnailAsync(client, assetId, token).ConfigureAwait(true);
                    return assetId;
                case ThumbnailTextureFit.Rescale:
                    var codestream = await Task.Run(() =>
                    {
                        var image = Jpeg2000Decoder.DecodeRgba(bytes);
                        return ThumbnailImageEncoding.Encode(image.Rgba, image.Width, image.Height);
                    }, token).ConfigureAwait(true);
                    return await UploadAsync(client, codestream, token).ConfigureAwait(true);
                default:
                    throw new InvalidOperationException(
                        $"Thumbnails must be square and {ThumbnailImageEncoding.MinimumDimension}-{ThumbnailImageEncoding.MaximumDimension} px or larger; this texture is {info.Width} x {info.Height}.");
            }
        });

        /// <summary>
        /// onPasteFromClipboard: a pasted id that names an inventory texture uses its asset when the owner may copy and
        /// transfer it (ThumbnailInsufficientPermissions otherwise); any other id is taken as a texture asset id.
        /// </summary>
        public async Task<bool> PasteAsync(string? text)
        {
            if (Guid.TryParse(text?.Trim(), out var id) == false || id == Guid.Empty)
            {
                Status = "The clipboard does not hold a texture id.";
                return false;
            }

            if (_owner.Client is { } client)
            {
                InventoryItemDetails? details = null;
                try
                {
                    details = await client.Inventory.FetchItemDetailsAsync(id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Not an inventory item: assume a texture asset id.
                }

                if (details is { Item.AssetType: 0 })
                {
                    const uint CopyTransfer = 0x8000 | 0x2000;
                    if (((details.OwnerMask ?? 0) & CopyTransfer) != CopyTransfer || details.AssetId is not { } asset || asset == Guid.Empty)
                    {
                        Status = "You do not have enough permissions on that texture to use it as a thumbnail.";
                        return false;
                    }

                    id = asset;
                }
            }

            return await UseTextureAsync(id).ConfigureAwait(true);
        }

        /// <summary>onRemove (after its confirmation): clears the thumbnail.</summary>
        public Task<bool> RemoveAsync() => RunAsync("Removing thumbnail…", async (client, token) =>
        {
            await SetThumbnailAsync(client, null, token).ConfigureAwait(true);
            return null;
        });

        /// <summary>
        /// The upload binds its asset to the first target; onUploadComplete then sets it on the rest
        /// (llfloaterchangeitemthumbnail.cpp:1008-1040).
        /// </summary>
        private async Task<Guid?> UploadAsync(SecondLifeClient client, byte[] codestream, CancellationToken token)
        {
            var asset = await client.Inventory.UploadThumbnailAsync(ObjectId, codestream, isCategory: IsFolder, cancellationToken: token).ConfigureAwait(true);
            DiagnosticsHub.Record("item-thumbnail", "Thumbnail uploaded.", new { objectId = ObjectId, asset, bytes = codestream.Length, targets = Targets.Count });
            for (var index = 1; index < Targets.Count; index++)
            {
                await SetTargetThumbnailAsync(client, Targets[index], asset, token).ConfigureAwait(true);
            }

            return asset;
        }

        /// <summary>setThumbnailId: every target gets the same thumbnail.</summary>
        private async Task SetThumbnailAsync(SecondLifeClient client, Guid? assetId, CancellationToken token)
        {
            foreach (var target in Targets)
            {
                await SetTargetThumbnailAsync(client, target, assetId, token).ConfigureAwait(true);
            }
        }

        private static async Task SetTargetThumbnailAsync(SecondLifeClient client, ThumbnailTarget target, Guid? assetId, CancellationToken token)
        {
            if (target.IsFolder)
            {
                await client.Inventory.UpdateFolderThumbnailAsync(target.Id, assetId, token).ConfigureAwait(true);
            }
            else
            {
                await client.Inventory.UpdateObjectThumbnailAsync(target.Id, assetId, token).ConfigureAwait(true);
            }
        }

        private async Task<bool> RunAsync(string busyText, Func<SecondLifeClient, CancellationToken, Task<Guid?>> action)
        {
            if (_owner.Client is not { } client)
            {
                Status = "Not connected.";
                return false;
            }

            if (IsBusy)
            {
                return false;
            }

            IsBusy = true;
            Status = busyText;
            try
            {
                var result = await action(client, _owner.SessionToken).ConfigureAwait(true);
                ThumbnailId = result;
                foreach (var target in Targets)
                {
                    _owner.RaiseInventoryThumbnailChanged(target.Id, target.IsFolder, result);
                }

                MultipleThumbnails = false;
                Status = result is null ? "Thumbnail removed." : "Thumbnail updated.";
                DiagnosticsHub.Record("item-thumbnail", "Thumbnail changed.", new { objectId = ObjectId, isFolder = IsFolder, thumbnail = result });
                return true;
            }
            catch (OperationCanceledException)
            {
                Status = "Cancelled.";
                return false;
            }
            catch (Exception error)
            {
                Status = error.Message;
                DiagnosticsHub.Record("item-thumbnail", "Thumbnail change failed.", new { objectId = ObjectId, code = error.GetType().Name, error.Message });
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadPreviewAsync()
        {
            if (_thumbnailId is not { } id || _owner.Client is not { } client)
            {
                Preview = null;
                return;
            }

            var bitmap = await _owner.Textures.GetTextureAsync(client, id, _owner.SessionToken, ThumbnailImageEncoding.MaximumDimension).ConfigureAwait(true);
            if (_thumbnailId == id)
            {
                Preview = bitmap;
            }
        }
    }
}
