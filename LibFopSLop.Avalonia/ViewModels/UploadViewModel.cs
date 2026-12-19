using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Explicit, cost-confirmed asset uploads. The viewer does not encode assets.</summary>
    public sealed class UploadViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private int _kindIndex;
        private string _filePath = string.Empty;
        private string _name = string.Empty;
        private string _description = string.Empty;
        private string _status = "Choose a file to upload.";
        private string _errorMessage = string.Empty;
        private bool _isBusy;

        public UploadViewModel(MainViewModel owner)
        {
            _owner = owner;
            BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => !IsBusy);
            UploadCommand = new AsyncRelayCommand(UploadAsync, () => !IsBusy && FilePath.Length > 0, ReportError);
            Kinds = ["Texture (JPEG2000)", "Sound (Ogg Vorbis)", "Animation (.anim)", "Snapshot (JPEG2000)"];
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
                }
            }
        }

        public string FilePath
        {
            get => _filePath;
            set
            {
                if (SetProperty(ref _filePath, value))
                {
                    OnPropertyChanged(nameof(FileName));
                    UploadCommand.RaiseCanExecuteChanged();
                    if (Name.Length == 0 && value.Length > 0)
                    {
                        Name = Path.GetFileNameWithoutExtension(value);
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
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string FormatHelp => KindIndex switch
        {
            0 => "Textures must already be encoded as JPEG2000 (raw codestream or JP2). This viewer does not convert images.",
            1 => "Sounds must be in the format the region's uploader accepts, normally Ogg Vorbis.",
            2 => "Animations must be in the Second Life .anim binary format.",
            _ => "Snapshots must be encoded as JPEG2000. This viewer does not render or capture the 3D scene.",
        };

        public string EstimatedCost
        {
            get
            {
                var benefits = _owner.Client?.Uploads.Benefits;
                var cost = KindIndex switch
                {
                    0 => benefits?.TextureUploadCost,
                    1 => benefits?.SoundUploadCost,
                    2 => benefits?.AnimationUploadCost,
                    _ => benefits?.TextureUploadCost,
                };
                return cost is { } value ? $"Estimated upload cost: L${value:N0}." : "The grid did not report an upload price; confirmation will show the standard charge.";
            }
        }

        public AsyncRelayCommand BrowseCommand { get; }
        public AsyncRelayCommand UploadCommand { get; }

        /// <summary>Assigned by the window; returns a file path chosen with the platform picker.</summary>
        public Func<Task<string?>>? BrowseRequested { get; set; }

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
