using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// LLFloaterBulkUpload (llfloaterbulkupload.cpp): the item count, the 2K warning with "Scale textures to a maximum of
    /// 1024px" (BulkUpload2KTextures), the total cost, then Upload runs do_bulk_upload. A folder upload mirrors the folder
    /// tree into a new inventory folder named after it (start_folder_recursive_upload, llviewermenufile.cpp:1550-1600).
    /// </summary>
    public sealed class BulkUploadViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly IReadOnlyList<string> _files;
        private readonly string? _localDirectory;
        private readonly Func<string, (int Width, int Height)?> _readDimensions;
        private readonly bool _hasLargeTextures;
        private BulkUploadPlan _plan;
        private string _status = string.Empty;
        private bool _isBusy;
        private bool _finished;
        private int _uploaded;
        private int _failed;
        private int _charged;

        public BulkUploadViewModel(MainViewModel owner, IReadOnlyList<string> files, string? localDirectory, Func<string, (int Width, int Height)?>? readDimensions = null)
        {
            _owner = owner;
            _files = files;
            _localDirectory = localDirectory;
            _readDimensions = readDimensions ?? BulkUploadPlanner.ReadTextureDimensions;
            // The warning panel is decided once from the 2K pricing, as postBuild keeps mHas2kTextures.
            _plan = BulkUploadPlanner.Plan(_files, _owner.Client?.Uploads.Benefits, allow2k: true, _readDimensions);
            _hasLargeTextures = _plan.LargeTextureCount > 0;
            if (Allow2kTextures == false)
            {
                _plan = BulkUploadPlanner.Plan(_files, _owner.Client?.Uploads.Benefits, allow2k: false, _readDimensions);
            }

            UploadCommand = new AsyncRelayCommand(UploadAsync, () => _isBusy == false && _finished == false && _plan.Entries.Count > 0);
        }

        public BulkUploadPlan Plan => _plan;

        public string? LocalDirectory => _localDirectory;

        public string CountText => $"Number of items to upload: {_plan.Entries.Count}";

        public string CostText => $"Upload cost: L${_plan.TotalCost:N0}";

        public bool ShowLargeTextureOptions => _hasLargeTextures;

        public string? Notice => _plan.Notice;

        public bool HasNotice => _plan.Notice is not null;

        public string FolderText => _localDirectory is null
            ? "Items go to the default folder for their type."
            : $"Items go to a new inventory folder \"{RootFolderName(_localDirectory)}\", with a folder for each subfolder.";

        /// <summary>BulkUpload2KTextures (persisted, default on): textures keep up to 2048 px.</summary>
        public bool Allow2kTextures
        {
            get => _owner.BulkUpload2KTextures;
            set
            {
                if (_owner.BulkUpload2KTextures == value)
                {
                    return;
                }

                _owner.BulkUpload2KTextures = value;
                _plan = BulkUploadPlanner.Plan(_files, _owner.Client?.Uploads.Benefits, value, _readDimensions);
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScaleTo1024));
                OnPropertyChanged(nameof(Plan));
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(CostText));
                UploadCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>The floater's checkbox shows the inverse of BulkUpload2KTextures.</summary>
        public bool ScaleTo1024
        {
            get => Allow2kTextures == false;
            set => Allow2kTextures = value == false;
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public int Uploaded => _uploaded;

        public int Failed => _failed;

        public int Charged => _charged;

        public AsyncRelayCommand UploadCommand { get; }

        /// <summary>Raised when the uploads finish so the window can stay open with the summary.</summary>
        public event EventHandler? Completed;

        internal static string RootFolderName(string directory)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
            return string.IsNullOrWhiteSpace(name) ? "Uploaded Folder" : name;
        }

        private async Task UploadAsync()
        {
            var client = _owner.Client;
            if (client is null || _plan.Entries.Count == 0)
            {
                return;
            }

            IsBusy = true;
            _uploaded = 0;
            _failed = 0;
            _charged = 0;
            var token = _owner.SessionToken;
            var permissions = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions();
            var folders = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (_localDirectory is not null)
                {
                    // AIS rejects a null parent, so the new folder goes under the inventory root.
                    var root = client.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("The inventory has not loaded yet.");
                    var created = await client.Inventory.CreateFolderAsync(root, RootFolderName(_localDirectory), token).ConfigureAwait(true);
                    folders[string.Empty] = created.Id;
                }

                for (var index = 0; index < _plan.Entries.Count; index++)
                {
                    var entry = _plan.Entries[index];
                    Status = $"Uploading {index + 1} of {_plan.Entries.Count}: {entry.AssetName}…";
                    try
                    {
                        var folderId = _localDirectory is null ? (Guid?)null : await ResolveFolderAsync(client, folders, entry.Path, token).ConfigureAwait(true);
                        var bytes = await File.ReadAllBytesAsync(entry.Path, token).ConfigureAwait(true);
                        UploadedAsset result;
                        switch (entry.Kind)
                        {
                            case AssetUploadKind.Texture:
                                var target = (entry.TargetWidth, entry.TargetHeight);
                                var codestream = LocalImageDecoder.IsJpeg2000(bytes) && entry.SourceWidth == target.TargetWidth && entry.SourceHeight == target.TargetHeight
                                    ? bytes
                                    : await Task.Run(() => BulkUploadPlanner.PrepareTexture(bytes, target.TargetWidth, target.TargetHeight), token).ConfigureAwait(true);
                                result = await client.Uploads.UploadTextureAsync(codestream, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                                break;
                            case AssetUploadKind.Sound:
                                result = await client.Uploads.UploadSoundAsync(bytes, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                                break;
                            default:
                                result = await client.Uploads.UploadAnimationAsync(bytes, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                                break;
                        }

                        _uploaded++;
                        _charged += result.UploadPrice;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // do_bulk_upload moves on to the next file when one fails.
                        _failed++;
                        DiagnosticsHub.Record("upload", "Bulk upload item failed.", new { entry.Path, error = ErrorText.Describe(exception) });
                    }
                }

                Status = _failed == 0
                    ? $"Uploaded {_uploaded} items for L${_charged:N0}."
                    : $"Uploaded {_uploaded} items for L${_charged:N0}; {_failed} failed.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Status = $"The upload stopped: {ErrorText.Describe(exception)}";
            }
            finally
            {
                _finished = true;
                IsBusy = false;
                DiagnosticsHub.Record("upload", "Bulk upload finished.", new { uploaded = _uploaded, failed = _failed, charged = _charged, folder = _localDirectory });
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                Completed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Creates the inventory folders for a file's subfolders on first use (upload_folder_recursive_impl).</summary>
        private async Task<Guid> ResolveFolderAsync(SecondLifeClient client, Dictionary<string, Guid> folders, string path, CancellationToken token)
        {
            var relative = Path.GetRelativePath(_localDirectory!, Path.GetDirectoryName(path) ?? _localDirectory!);
            if (relative == ".")
            {
                relative = string.Empty;
            }

            if (folders.TryGetValue(relative, out var existing))
            {
                return existing;
            }

            var parentRelative = Path.GetDirectoryName(relative) ?? string.Empty;
            var parent = await ResolveFolderAsync(client, folders, Path.Combine(_localDirectory!, parentRelative, "_"), token).ConfigureAwait(true);
            var created = await client.Inventory.CreateFolderAsync(parent, Path.GetFileName(relative), token).ConfigureAwait(true);
            folders[relative] = created.Id;
            return created.Id;
        }
    }
}
