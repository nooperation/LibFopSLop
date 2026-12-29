using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// LLFloaterBulkUpload (llfloaterbulkupload.cpp): the item count, the 2K warning with "Scale textures to a maximum of
    /// 1024px" (BulkUpload2KTextures), the total cost, then Upload runs do_bulk_upload. A folder upload mirrors the folder
    /// tree into a new inventory folder named after it (start_folder_recursive_upload, llviewermenufile.cpp:1550-1600), with
    /// folders for the materials of glTF files and their textures (upload_gltf_files_to_subfolders, :1511). What failed can be tried again.
    /// </summary>
    public sealed class BulkUploadViewModel : ObservableObject
    {
        private const int MostFailuresShown = 5;

        private readonly MainViewModel _owner;
        private readonly IReadOnlyList<string> _files;
        private readonly string? _localDirectory;
        private readonly SurfaceUploader _materials;
        private readonly Dictionary<string, Guid> _folders = new(StringComparer.OrdinalIgnoreCase);

        // Files whose materials are not all made yet
        private readonly Dictionary<string, ImportedSurfaces> _materialFiles = new(StringComparer.OrdinalIgnoreCase);
        private bool _hasLargeTextures;
        private BulkUploadPlan _plan = new([], 0, 0, 0, 0);
        private IReadOnlyList<string> _failures = [];
        private string _status = string.Empty;
        private int _planning;
        private bool _isBusy;
        private bool _started;
        private bool _finished;
        private int _uploaded;
        private int _charged;

        public BulkUploadViewModel(MainViewModel owner, IReadOnlyList<string> files, string? localDirectory)
        {
            _owner = owner;
            _files = files;
            _localDirectory = localDirectory;
            _materials = new SurfaceUploader(owner, static _ => { });
            UploadCommand = new AsyncRelayCommand(UploadAsync, () => IsPlanning == false && _isBusy == false && _finished == false && _plan.Entries.Count > 0);
            Planned = PlanAsync();
        }

        /// <summary>Done when the files have been looked at.</summary>
        internal Task Planned { get; private set; }

        public BulkUploadPlan Plan => _plan;

        public string? LocalDirectory => _localDirectory;

        public bool IsPlanning => _planning > 0;

        public bool IsFinished => _finished;

        public string CountText => IsPlanning ? $"Checking {_files.Count} files…" : $"Number of items to upload: {_plan.Entries.Sum(static entry => entry.ItemCount)}";

        public string CostText => IsPlanning ? string.Empty : $"Upload cost: L${_plan.TotalCost:N0}";

        public string UploadLabel => _failures.Count > 0 && _isBusy == false ? "Try the failed ones again" : "Upload";

        public bool ShowLargeTextureOptions => _hasLargeTextures && _started == false;

        public string? Notice => IsPlanning ? null : _plan.Notice;

        public bool HasNotice => Notice is not null;

        public string FolderText => _localDirectory is null
            ? "Items go to the default folder for their type."
            : $"Items go to a new inventory folder \"{RootFolderName(_localDirectory)}\", with a folder for each subfolder.";

        /// <summary>BulkUpload2KTextures (persisted, default on): textures keep up to 2048 px.</summary>
        public bool Allow2kTextures
        {
            get => _owner.BulkUpload2KTextures;
            set
            {
                if (_owner.BulkUpload2KTextures == value || _started)
                {
                    return;
                }

                _owner.BulkUpload2KTextures = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScaleTo1024));
                Planned = PlanAsync();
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
                    RefreshPlan();
                }
            }
        }

        public int Uploaded => _uploaded;

        public int Failed => _failures.Count;

        /// <summary>The files that failed, each with the reason.</summary>
        public IReadOnlyList<string> Failures => _failures;

        public string FailureText => string.Join('\n', _failures.Take(MostFailuresShown))
            + (_failures.Count > MostFailuresShown ? $"\nand {_failures.Count - MostFailuresShown} more." : string.Empty);

        public bool HasFailures => _failures.Count > 0;

        public int Charged => _charged;

        public AsyncRelayCommand UploadCommand { get; }

        /// <summary>Raised when the uploads finish so the window can stay open with the summary.</summary>
        public event EventHandler? Completed;

        internal static string RootFolderName(string directory)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
            return string.IsNullOrWhiteSpace(name) ? "Uploaded Folder" : name;
        }

        /// <summary>Reads every file, which can take a while for a folder of them, so it is done off the UI thread.</summary>
        private async Task PlanAsync()
        {
            var benefits = _owner.Client?.Uploads.Benefits;
            var allow2k = Allow2kTextures;
            _planning++;
            RefreshPlan();
            try
            {
                var (plan, hasLarge) = await Task.Run(() =>
                {
                    // Whether to offer the smaller size is decided from the 2K pricing, as postBuild keeps mHas2kTextures.
                    var large = PlanFor(true);
                    return (allow2k ? large : PlanFor(false), large.LargeTextureCount > 0);
                }).ConfigureAwait(true);
                if (allow2k == Allow2kTextures && _started == false)
                {
                    _plan = plan;
                    _hasLargeTextures = hasLarge;
                    DiagnosticsHub.Record("upload", "Bulk upload planned.", new
                    {
                        files = _files.Count,
                        items = plan.Entries.Count,
                        cost = plan.TotalCost,
                        bvh = plan.BvhCount,
                        large = plan.LargeTextureCount,
                        notice = plan.Notice,
                        folder = _localDirectory,
                    });
                }
            }
            catch (Exception exception)
            {
                Status = ErrorText.Describe(exception);
            }
            finally
            {
                _planning--;
                RefreshPlan();
            }

            BulkUploadPlan PlanFor(bool large) => BulkUploadPlanner.Plan(_files, benefits, large, BulkUploadPlanner.ReadTextureDimensions, SoundFiles.IsUsable,
                path => BulkUploadPlanner.ReadMaterials(path, benefits, large));
        }

        private void RefreshPlan()
        {
            OnPropertyChanged(nameof(Plan));
            OnPropertyChanged(nameof(IsPlanning));
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(CostText));
            OnPropertyChanged(nameof(Notice));
            OnPropertyChanged(nameof(HasNotice));
            OnPropertyChanged(nameof(ShowLargeTextureOptions));
            OnPropertyChanged(nameof(UploadLabel));
            OnPropertyChanged(nameof(FailureText));
            OnPropertyChanged(nameof(HasFailures));
            UploadCommand.RaiseCanExecuteChanged();
        }

        private async Task UploadAsync()
        {
            var client = _owner.Client;
            if (client is null || _plan.Entries.Count == 0)
            {
                return;
            }

            _started = true;
            _failures = [];
            IsBusy = true;
            var token = _owner.SessionToken;
            var permissions = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions();
            var left = new List<BulkUploadEntry>(_plan.Entries);
            var failures = new List<string>();
            try
            {
                if (_localDirectory is not null && _folders.ContainsKey(string.Empty) == false)
                {
                    // AIS rejects a null parent, so the new folder goes under the inventory root.
                    var root = client.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("The inventory has not loaded yet.");
                    var created = await client.Inventory.CreateFolderAsync(root, RootFolderName(_localDirectory), token).ConfigureAwait(true);
                    _folders[string.Empty] = created.Id;
                }

                for (var index = 0; index < _plan.Entries.Count; index++)
                {
                    var entry = _plan.Entries[index];
                    Status = $"Uploading {index + 1} of {_plan.Entries.Count}: {entry.AssetName}…";
                    _owner.LongWorkProgress = (double)index / _plan.Entries.Count;
                    try
                    {
                        await UploadEntryAsync(client, entry, permissions, token).ConfigureAwait(true);
                        left.Remove(entry);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // do_bulk_upload moves on to the next file when one fails.
                        failures.Add($"{Path.GetFileName(entry.Path)}: {ErrorText.Describe(exception)}");
                        DiagnosticsHub.Record("upload", "Bulk upload item failed.", new { entry.Path, error = ErrorText.Describe(exception) });
                    }
                }

                Status = failures.Count == 0
                    ? $"Uploaded {_uploaded} items for L${_charged:N0}."
                    : $"Uploaded {_uploaded} items for L${_charged:N0}; {failures.Count} failed.";
                _finished = failures.Count == 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Status = $"The upload stopped: {ErrorText.Describe(exception)}";
            }
            catch (OperationCanceledException)
            {
                // Signed out: the session the plan was made for is gone
                Status = $"The upload stopped after {_uploaded} items for L${_charged:N0}.";
                _finished = true;
            }
            finally
            {
                _failures = failures;
                _plan = new BulkUploadPlan(left, left.Count, CostOf(left), 0, 0);
                IsBusy = false;
                _owner.LongWorkProgress = null;
                DiagnosticsHub.Record("upload", "Bulk upload finished.", new { uploaded = _uploaded, failed = Failed, charged = _charged, folder = _localDirectory });
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                Completed?.Invoke(this, EventArgs.Empty);
            }
        }

        private async Task UploadEntryAsync(SecondLifeClient client, BulkUploadEntry entry, AssetUploadPermissions? permissions, CancellationToken token)
        {
            if (entry.Kind == BulkUploadKind.Materials)
            {
                await UploadMaterialsAsync(client, entry, token).ConfigureAwait(true);
                return;
            }

            var folderId = _localDirectory is null ? (Guid?)null : await ResolveFolderAsync(client, entry.Path, token).ConfigureAwait(true);
            var bytes = await File.ReadAllBytesAsync(entry.Path, token).ConfigureAwait(true);
            UploadedAsset result;
            switch (entry.Kind)
            {
                case BulkUploadKind.Texture:
                    var (width, height) = (entry.TargetWidth, entry.TargetHeight);
                    var codestream = LocalImageDecoder.IsJpeg2000(bytes) && entry.SourceWidth == width && entry.SourceHeight == height
                        ? bytes
                        : await Task.Run(() => BulkUploadPlanner.PrepareTexture(bytes, width, height), token).ConfigureAwait(true);
                    result = await client.Uploads.UploadTextureAsync(codestream, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                    break;
                case BulkUploadKind.Sound:
                    var sound = await Task.Run(() => SoundFiles.Prepare(bytes), token).ConfigureAwait(true);
                    result = await client.Uploads.UploadSoundAsync(sound, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                    break;
                default:
                    result = await client.Uploads.UploadAnimationAsync(bytes, entry.AssetName, string.Empty, folderId, token, permissions).ConfigureAwait(true);
                    break;
            }

            _uploaded++;
            _charged += result.UploadPrice;
        }

        private async Task UploadMaterialsAsync(SecondLifeClient client, BulkUploadEntry entry, CancellationToken token)
        {
            if (_materialFiles.TryGetValue(entry.Path, out var file) == false)
            {
                file = _materialFiles[entry.Path] = await Task.Run(() => ImportedSurfaces.Load(entry.Path), token).ConfigureAwait(true);
            }

            Guid? materialFolder = null;
            Guid? textureFolder = null;
            if (_localDirectory is not null)
            {
                var directory = Path.GetDirectoryName(entry.Path) ?? _localDirectory;
                materialFolder = await ResolveFolderAsync(client, Path.Combine(directory, "Materials", "_"), token).ConfigureAwait(true);
                textureFolder = await ResolveFolderAsync(client, Path.Combine(directory, "Textures", "_"), token).ConfigureAwait(true);
            }

            var stem = Path.GetFileNameWithoutExtension(entry.Path);
            var allow2k = Allow2kTextures;
            for (var index = 0; index < file.Surfaces.Count; index++)
            {
                var surface = file.Surfaces[index];
                if (_materials.IsStored(surface))
                {
                    continue;
                }

                var textures = await Task.Run(() => SurfaceTexturePreparation.Plan(surface, allow2k).Textures, token).ConfigureAwait(true);
                var name = SurfaceUploader.ItemName(stem, surface.Name, file.SceneName, index, file.Surfaces.Count);
                var before = _materials.Paid;
                try
                {
                    await _materials.UploadAsync(client, new SurfaceUpload(surface, name, false, textures), materialFolder, textureFolder, token).ConfigureAwait(true);
                    _uploaded++;
                }
                finally
                {
                    _charged += _materials.Paid - before;
                }
            }

            _materialFiles.Remove(entry.Path);
        }

        /// <summary>What another try costs: textures that were sent before a material failed are paid for.</summary>
        private int CostOf(IReadOnlyList<BulkUploadEntry> entries)
        {
            var paid = new HashSet<string>(_materials.Uploaded, StringComparer.Ordinal);
            return entries.Sum(entry => entry.Materials is { } materials
                ? materials.Textures.Where(texture => paid.Add(texture.Key)).Sum(static texture => texture.Cost)
                : entry.Cost);
        }

        /// <summary>Creates the inventory folders for a file's subfolders on first use (upload_folder_recursive_impl).</summary>
        private async Task<Guid> ResolveFolderAsync(SecondLifeClient client, string path, CancellationToken token)
        {
            var relative = Path.GetRelativePath(_localDirectory!, Path.GetDirectoryName(path) ?? _localDirectory!);
            if (relative == ".")
            {
                relative = string.Empty;
            }

            if (_folders.TryGetValue(relative, out var existing))
            {
                return existing;
            }

            var parentRelative = Path.GetDirectoryName(relative) ?? string.Empty;
            var parent = await ResolveFolderAsync(client, Path.Combine(_localDirectory!, parentRelative, "_"), token).ConfigureAwait(true);
            var created = await client.Inventory.CreateFolderAsync(parent, Path.GetFileName(relative), token).ConfigureAwait(true);
            _folders[relative] = created.Id;
            return created.Id;
        }
    }
}
