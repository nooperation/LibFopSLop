using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Sounds;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Explicit, cost-confirmed asset uploads. Pictures and <c>.wav</c> sounds are converted, animations are sent as they are.</summary>
    public sealed class UploadViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private int _kindIndex;
        private string _filePath = string.Empty;
        private string _name = string.Empty;
        private string _description = string.Empty;
        private string _status = "Choose a file to upload.";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private readonly SoundPreviewService _preview = new();
        private byte[]? _sound;
        private string _soundText = string.Empty;

        public UploadViewModel(MainViewModel owner)
        {
            _owner = owner;
            BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => !IsBusy);
            PasteCommand = new AsyncRelayCommand(PasteAsync, () => !IsBusy, ReportError);
            UploadCommand = new AsyncRelayCommand(UploadAsync, () => !IsBusy && FilePath.Length > 0 && !IsSoundUnusable, ReportError);
            ListenCommand = new RelayCommand(Listen);
            _preview.PlaybackStopped += (_, _) => OnPropertyChanged(nameof(ListenLabel));
            Kinds = ["Texture", "Sound", "Animation (.anim)", "Snapshot"];
        }

        public IReadOnlyList<string> Kinds { get; }

        public int KindIndex
        {
            get => _kindIndex;
            set
            {
                if (SetProperty(ref _kindIndex, Math.Clamp(value, 0, 3)))
                {
                    OnPropertyChanged(nameof(EstimatedCost));
                    OnPropertyChanged(nameof(FormatHelp));
                    OnPropertyChanged(nameof(CanListen));
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string FilePath
        {
            get => _filePath;
            set
            {
                var nameOfLast = NameFor(_filePath);
                if (SetProperty(ref _filePath, value))
                {
                    _picture = LocalImageSize(value);
                    KindIndex = KindOf(value, KindIndex);
                    _ = LoadSoundAsync(value);
                    OnPropertyChanged(nameof(FileName));
                    OnPropertyChanged(nameof(EstimatedCost));
                    OnPropertyChanged(nameof(FormatHelp));
                    UploadCommand.RaiseCanExecuteChanged();
                    if ((Name.Length == 0 || Name == nameOfLast) && value.Length > 0)
                    {
                        Name = NameFor(value);
                    }
                }
            }
        }

        public string FileName => FilePath.Length == 0 ? "(no file chosen)" : Path.GetFileName(FilePath);

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    BrowseCommand.RaiseCanExecuteChanged();
                    PasteCommand.RaiseCanExecuteChanged();
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        private (int Width, int Height)? _picture;

        private bool IsPicture => KindIndex is 0 or 3;

        private bool IsSoundUnusable => KindIndex == 1 && _sound is null && _soundText.Length > 0;

        private static string NameFor(string path) => BulkUploadPlanner.SanitizeAssetName(Path.GetFileNameWithoutExtension(path));

        /// <summary>What the file's ending says it is; the choice made stays when it says nothing, or both are pictures.</summary>
        internal static int KindOf(string path, int chosen) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".wav" or ".ogg" => 1,
            ".anim" => 2,
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".jp2" or ".j2k" or ".j2c" => chosen == 3 ? 3 : 0,
            _ => chosen,
        };

        private static (int Width, int Height)? LocalImageSize(string path) => File.Exists(path) ? BulkUploadPlanner.ReadTextureDimensions(path) : null;

        /// <summary>The size a picture is uploaded in: powers of two, as in the bulk upload.</summary>
        private (int Width, int Height)? PictureTarget =>
            _picture is { } size ? BulkUploadPlanner.TargetTextureSize(size.Width, size.Height, _owner.BulkUpload2KTextures) : null;

        public string FormatHelp => KindIndex switch
        {
            0 or 3 when _picture is { } size && PictureTarget is { } target => size == target
                ? $"{size.Width} x {size.Height} pixels."
                : $"{size.Width} x {size.Height} pixels, uploaded as {target.Width} x {target.Height}. The grid only takes sides that are powers of two.",
            0 or 3 => "PNG, JPEG, BMP, TGA or JPEG2000. The sides are fitted to powers of two.",
            1 when _soundText.Length > 0 => _soundText,
            1 => $"A .wav file of at most {WaveSound.LongestSeconds:0} seconds, or Ogg Vorbis. The sound is made mono.",
            _ => "The Second Life .anim format, sent as it is. For .bvh files and settings use File > Upload an animation.",
        };

        public string EstimatedCost
        {
            get
            {
                var benefits = _owner.Client?.Uploads.Benefits;
                var cost = KindIndex switch
                {
                    0 or 3 when benefits is not null && PictureTarget is { } target => BulkUploadPlanner.TextureCost(target.Width, target.Height, benefits),
                    1 => benefits?.SoundUploadCost,
                    2 => benefits?.AnimationUploadCost,
                    _ => benefits?.TextureUploadCost,
                };
                return cost is { } value ? $"Estimated upload cost: L${value:N0}." : "The grid did not report an upload price; confirmation will show the standard charge.";
            }
        }

        public AsyncRelayCommand BrowseCommand { get; }
        public AsyncRelayCommand PasteCommand { get; }
        public AsyncRelayCommand UploadCommand { get; }
        public RelayCommand ListenCommand { get; }

        public bool CanListen => KindIndex == 1 && _sound is not null;

        public string ListenLabel => _preview.IsPlaying ? "Stop" : "Listen";

        public void Dispose() => _preview.Dispose();

        /// <summary>Assigned by the window; returns a file path chosen with the platform picker.</summary>
        public Func<Task<string?>>? BrowseRequested { get; set; }

        /// <summary>Converts a chosen sound at once, so that its length or its fault is seen, and it can be heard, before paying.</summary>
        private async Task LoadSoundAsync(string path)
        {
            _preview.Stop();
            byte[]? sound = null;
            var text = string.Empty;
            if (KindOf(path, 0) == 1 && File.Exists(path))
            {
                try
                {
                    (sound, text) = await Task.Run(() =>
                    {
                        var prepared = SoundFiles.Prepare(File.ReadAllBytes(path));
                        var info = SoundPreviewService.ReadInfo(prepared);
                        return (prepared, $"{info.Duration.TotalSeconds:0.0} seconds, {prepared.Length / 1024.0:N0} KB as Ogg Vorbis.");
                    }).ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    text = exception is SoundFileException ? exception.Message : "The file is not a sound this viewer can read.";
                }
            }

            if (path == FilePath)
            {
                _sound = sound;
                _soundText = text;
                OnPropertyChanged(nameof(FormatHelp));
                OnPropertyChanged(nameof(CanListen));
                OnPropertyChanged(nameof(ListenLabel));
                UploadCommand.RaiseCanExecuteChanged();
            }
        }

        private void Listen()
        {
            if (_preview.IsPlaying)
            {
                _preview.Stop();
            }
            else if (_sound is not null)
            {
                try
                {
                    _preview.Play(_sound);
                }
                catch (Exception exception)
                {
                    ReportError(exception);
                }
            }

            OnPropertyChanged(nameof(ListenLabel));
        }

        private async Task BrowseAsync()
        {
            if (BrowseRequested is null)
            {
                return;
            }

            var path = await BrowseRequested().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(path))
            {
                FilePath = path;
                Status = $"Selected {FileName}.";
            }
        }

        /// <summary>Assigned by the window; returns the path of what is on the clipboard.</summary>
        public Func<Task<string?>>? PasteRequested { get; set; }

        private async Task PasteAsync()
        {
            ErrorMessage = string.Empty;
            if (PasteRequested is null)
            {
                return;
            }

            if (await PasteRequested().ConfigureAwait(true) is { } path)
            {
                FilePath = path;
                Status = "Taken from the clipboard.";
            }
            else
            {
                Status = "There is no picture or file on the clipboard.";
            }
        }

        private async Task UploadAsync()
        {
            var client = _owner.Client;
            if (client is null || _owner.ConfirmAsync is null)
            {
                return;
            }

            if (!File.Exists(FilePath))
            {
                ErrorMessage = "The selected file no longer exists.";
                return;
            }

            var kind = (AssetUploadKind)KindIndex;
            var fileSize = new FileInfo(FilePath).Length;
            var confirmed = await _owner.ConfirmAsync(
                "Upload asset?",
                $"Upload {FileName} ({fileSize:N0} bytes) as {Kinds[KindIndex]}?\n\n{EstimatedCost}\n\nThe upload may spend Linden dollars and cannot be cancelled once submitted.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Reading file…";
            try
            {
                var bytes = await File.ReadAllBytesAsync(FilePath, _owner.SessionToken).ConfigureAwait(true);
                if (IsPicture && LocalImageDecoder.IsJpeg2000(bytes) == false)
                {
                    if (PictureTarget is not { } target)
                    {
                        throw new InvalidOperationException("The file is not an image this viewer can read.");
                    }

                    Status = "Converting…";
                    bytes = await Task.Run(() => BulkUploadPlanner.PrepareTexture(bytes, target.Width, target.Height), _owner.SessionToken).ConfigureAwait(true);
                }

                if (kind == AssetUploadKind.Sound)
                {
                    bytes = await Task.Run(() => SoundFiles.Prepare(bytes), _owner.SessionToken).ConfigureAwait(true);
                }

                Status = "Uploading…";
                var name = string.IsNullOrWhiteSpace(Name) ? Path.GetFileNameWithoutExtension(FilePath) : Name.Trim();
                // LLFloaterNameDesc / LLFloaterBvhPreview / the image preview take the "Uploads" defaults.
                var uploadPermissions = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions();
                UploadedAsset result = kind switch
                {
                    AssetUploadKind.Texture => await client.Uploads.UploadTextureAsync(bytes, name, Description, cancellationToken: _owner.SessionToken, permissions: uploadPermissions).ConfigureAwait(true),
                    AssetUploadKind.Sound => await client.Uploads.UploadSoundAsync(bytes, name, Description, cancellationToken: _owner.SessionToken, permissions: uploadPermissions).ConfigureAwait(true),
                    AssetUploadKind.Animation => await client.Uploads.UploadAnimationAsync(bytes, name, Description, cancellationToken: _owner.SessionToken, permissions: uploadPermissions).ConfigureAwait(true),
                    _ => await client.Uploads.UploadSnapshotAsync(bytes, name, Description, cancellationToken: _owner.SessionToken).ConfigureAwait(true),
                };
                Status = $"Uploaded {name} for L${result.UploadPrice:N0}. Inventory item {result.ItemId}.";
                _owner.Announcer.Announce($"Upload complete. Charged L${result.UploadPrice:N0}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The upload failed.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}
