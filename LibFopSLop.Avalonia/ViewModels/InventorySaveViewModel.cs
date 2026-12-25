using System.Text;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Saves a folder of the inventory with everything below it as files in a new folder of this computer. Nothing that is
    /// there is overwritten, and what could not be saved is listed in a file of its own.
    /// </summary>
    public sealed class InventorySaveViewModel : ObservableObject
    {
        public const string ReportName = "not saved.csv";

        private const int SaversAtOnce = 4;

        private readonly MainViewModel _owner;
        private readonly InventoryTreeNodeViewModel _root;
        private readonly List<string> _refused = [];
        private CancellationTokenSource? _running;
        private bool _scripts = true;
        private bool _notecards = true;
        private bool _textures = true;
        private bool _landmarks = true;
        private bool _sounds = true;
        private string _status = string.Empty;
        private double _progress;
        private string? _savedTo;

        public InventorySaveViewModel(MainViewModel owner, InventoryTreeNodeViewModel root)
        {
            _owner = owner;
            _root = root;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => IsSaving == false && (Scripts || Notecards || Textures || Landmarks || Sounds));
            StopCommand = new RelayCommand(Stop, () => IsSaving);
        }

        public AsyncRelayCommand SaveCommand { get; }

        public RelayCommand StopCommand { get; }

        /// <summary>Asks for the folder of this computer to save in; null when nothing was chosen.</summary>
        public Func<Task<string?>>? FolderRequested { get; set; }

        public string Heading => $"Save “{_root.Name}” on this computer";

        public bool Scripts { get => _scripts; set => SetKind(ref _scripts, value); }

        public bool Notecards { get => _notecards; set => SetKind(ref _notecards, value); }

        public bool Textures { get => _textures; set => SetKind(ref _textures, value); }

        public bool Landmarks { get => _landmarks; set => SetKind(ref _landmarks, value); }

        public bool Sounds { get => _sounds; set => SetKind(ref _sounds, value); }

        public bool IsSaving => _running is not null;

        public bool CanChoose => IsSaving == false;

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        /// <summary>From 0 to 100.</summary>
        public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }

        public string? SavedTo
        {
            get => _savedTo;
            private set
            {
                if (SetProperty(ref _savedTo, value))
                {
                    OnPropertyChanged(nameof(HasSaved));
                }
            }
        }

        public bool HasSaved => SavedTo is not null;

        public void Stop()
        {
            _running?.Cancel();
        }

        private void SetKind(ref bool field, bool value)
        {
            if (SetProperty(ref field, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }

        private void SetRunning(CancellationTokenSource? running)
        {
            _running = running;
            OnPropertyChanged(nameof(IsSaving));
            OnPropertyChanged(nameof(CanChoose));
            SaveCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
        }

        private bool IsChosen(InventoryFileKind kind)
        {
            return kind switch
            {
                InventoryFileKind.Script => Scripts,
                InventoryFileKind.Notecard => Notecards,
                InventoryFileKind.Texture => Textures,
                InventoryFileKind.Landmark => Landmarks,
                InventoryFileKind.Sound or InventoryFileKind.Animation => Sounds,
                _ => false,
            };
        }

        /// <summary>What a restriction (RLV) does not let the user open is not saved either.</summary>
        private bool RlvPermitsChoice()
        {
            return (Scripts == false || _owner.RlvPermits(RlvViewerFeature.Script))
                && (Notecards == false || _owner.RlvPermits(RlvViewerFeature.Notecard))
                && (Textures == false || _owner.RlvPermits(RlvViewerFeature.Texture))
                && (Landmarks == false || _owner.RlvPermits(RlvViewerFeature.LocationDetails));
        }

        private async Task SaveAsync()
        {
            if (_owner.Client is not { } client)
            {
                Status = "Sign in to Second Life first.";
                return;
            }

            if (RlvPermitsChoice() == false)
            {
                Status = "A restriction (RLV) does not allow this now.";
                return;
            }

            if (FolderRequested is not { } ask || await ask().ConfigureAwait(true) is not { } parent)
            {
                return;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            SetRunning(stop);
            SavedTo = null;
            Progress = 0;
            _refused.Clear();
            var saved = 0;
            var others = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Status = "Reading the folders…";
                var jobs = new List<Job>();
                var root = NewFolder(parent, InventoryFileRules.SafeName(_root.Name));
                await CollectAsync(client, _root, root, _root.Name, jobs, () => others++, stop.Token).ConfigureAwait(true);
                var queue = new Queue<Job>(jobs);
                var done = 0;

                async Task RunAsync()
                {
                    while (stop.IsCancellationRequested == false && queue.TryDequeue(out var job))
                    {
                        try
                        {
                            await SaveItemAsync(client, job, stop.Token).ConfigureAwait(true);
                            saved++;
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception exception)
                        {
                            Refuse(job.Path, job.Item, ErrorText.Describe(exception));
                        }

                        done++;
                        Progress = 100.0 * done / jobs.Count;
                        Status = $"Saved {saved:N0} of {jobs.Count:N0} items…";
                    }
                }

                await Task.WhenAll(Enumerable.Range(0, SaversAtOnce).Select(_ => RunAsync())).ConfigureAwait(true);
                var stopped = stop.IsCancellationRequested;
                if (_refused.Count > 0)
                {
                    Directory.CreateDirectory(root);
                    // With a byte order mark, without which Excel reads the names wrong
                    await File.WriteAllLinesAsync(
                        Path.Combine(root, ReportName),
                        [CsvText.Row("Folder", "Name", "Type", "Reason"), .. _refused],
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                        CancellationToken.None).ConfigureAwait(true);
                }

                SavedTo = Directory.Exists(root) ? root : null;
                Status = Summary(saved, _refused.Count, others, stopped);
            }
            catch (OperationCanceledException)
            {
                Status = "Stopped before anything was saved.";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Status = $"Could not save: {ErrorText.Describe(exception)}";
            }
            finally
            {
                var stopped = stop.IsCancellationRequested;
                SetRunning(null);
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("inventory-save", "Saving a folder ended.", new
                {
                    folder = _root.Id,
                    saved,
                    refused = _refused.Count,
                    others,
                    stopped,
                    seconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
                    directory = SavedTo,
                });
            }
        }

        internal static string Summary(int saved, int refused, int others, bool stopped)
        {
            var text = $"{(stopped ? "Stopped. " : string.Empty)}Saved {saved:N0} {(saved == 1 ? "item" : "items")}.";
            if (refused > 0)
            {
                text += $" {refused:N0} could not be saved, see “{ReportName}”.";
            }

            if (others > 0)
            {
                text += $" {others:N0} {(others == 1 ? "item is" : "items are")} of kinds that were not chosen or cannot be files.";
            }

            return text;
        }

        private static string NewFolder(string parent, string name)
        {
            var path = Path.Combine(parent, name);
            for (var number = 2; Directory.Exists(path) || File.Exists(path); number++)
            {
                path = Path.Combine(parent, $"{name} ({number})");
            }

            return path;
        }

        private async Task CollectAsync(
            SecondLifeClient client,
            InventoryTreeNodeViewModel folder,
            string directory,
            string path,
            List<Job> jobs,
            Action countOther,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ReportName };
            foreach (var item in await ItemsOfAsync(client, folder, path, token).ConfigureAwait(true))
            {
                var kind = InventoryFileRules.KindOf(item);
                if (IsChosen(kind) == false)
                {
                    countOther();
                    continue;
                }

                if (InventoryFileRules.Refusal(item, _owner.SelfId) is { } reason)
                {
                    Refuse(path, item, reason);
                    continue;
                }

                var name = InventoryFileRules.UniqueName(InventoryFileRules.SafeName(item.Name), InventoryFileRules.ExtensionOf(kind), taken);
                jobs.Add(new Job(item, kind, directory, name, path));
            }

            foreach (var child in folder.Subfolders.ToArray())
            {
                // The Trash is saved when it is what the user chose
                if (child.IsTrash == false)
                {
                    var name = InventoryFileRules.UniqueName(InventoryFileRules.SafeName(child.Name), string.Empty, taken);
                    await CollectAsync(client, child, Path.Combine(directory, name), $"{path}/{child.Name}", jobs, countOther, token).ConfigureAwait(true);
                }
            }
        }

        private async Task<IReadOnlyList<InventoryItem>> ItemsOfAsync(SecondLifeClient client, InventoryTreeNodeViewModel folder, string path, CancellationToken token)
        {
            if (folder.IsLoaded)
            {
                return folder.AllItems.ToArray();
            }

            if (_owner.InventoryCache.FindFolderItems(folder.Id, folder.Source, static _ => true) is { } known)
            {
                return known;
            }

            try
            {
                var contents = await client.Inventory.FetchFolderAsync(folder.Id, folder.Source, token).ConfigureAwait(true);
                _owner.InventoryCache.Store(contents, folder.Source);
                return contents.Items;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
            {
                _refused.Add(CsvText.Row(path, string.Empty, "Folder", $"The folder could not be read: {ErrorText.Describe(exception)}"));
                return [];
            }
        }

        private void Refuse(string path, InventoryItem item, string reason)
        {
            _refused.Add(CsvText.Row(path, item.Name, InventoryText.AssetKind(item.AssetType, item.InventoryType), reason));
        }

        private async Task SaveItemAsync(SecondLifeClient client, Job job, CancellationToken token)
        {
            var bytes = await ReadAsync(client, job, token).ConfigureAwait(true);
            await Task.Run(() =>
            {
                Directory.CreateDirectory(job.Directory);
                using var stream = new FileStream(Path.Combine(job.Directory, job.FileName), FileMode.CreateNew, FileAccess.Write);
                stream.Write(bytes);
            }, token).ConfigureAwait(true);
        }

        private async Task<byte[]> ReadAsync(SecondLifeClient client, Job job, CancellationToken token)
        {
            var item = job.Item;
            switch (job.Kind)
            {
                case InventoryFileKind.Script:
                    var script = await client.Inventory.GetScriptSourceAsync(item.Id, token).ConfigureAwait(true);
                    return Encoding.UTF8.GetBytes(script.Source);
                case InventoryFileKind.Notecard:
                    if (item.AssetId == Guid.Empty)
                    {
                        // Made and never written in
                        return [];
                    }

                    var asset = await client.Inventory.GetInventoryAssetAsync(item.Id, InventorySource.Personal, ViewerAssetType.Notecard, token).ConfigureAwait(true);
                    var notecard = NotecardCodec.DecodeContents(asset);
                    return Encoding.UTF8.GetBytes(NotecardEmbeddedText.ToDisplay(notecard.Text, NotecardEmbeddedText.Rows(notecard.Items)));
                case InventoryFileKind.Texture:
                    var texture = await client.Inventory.GetTextureAsync(await AssetIdAsync(client, item, token).ConfigureAwait(true), token).ConfigureAwait(true);
                    return await UiImageDecodeGate.Shared.RunAsync(() => ToPng(texture), token).ConfigureAwait(true);
                case InventoryFileKind.Landmark:
                    var target = await LandmarkService.ResolveAsync(client, item.Id, InventorySource.Personal, item.Name, token).ConfigureAwait(true);
                    return Encoding.ASCII.GetBytes($"[InternetShortcut]\r\nURL={InventoryViewModel.RequireLandmarkSlurl(target)}\r\n");
                case InventoryFileKind.Sound:
                    return await client.Inventory.GetSoundAsync(await AssetIdAsync(client, item, token).ConfigureAwait(true), token).ConfigureAwait(true);
                case InventoryFileKind.Animation:
                    return await client.Inventory.GetAnimationAsync(await AssetIdAsync(client, item, token).ConfigureAwait(true), token).ConfigureAwait(true);
                default:
                    throw new InvalidOperationException("This kind of item cannot be a file.");
            }
        }

        private static async Task<Guid> AssetIdAsync(SecondLifeClient client, InventoryItem item, CancellationToken token)
        {
            if (item.AssetId is { } known && known != Guid.Empty)
            {
                return known;
            }

            var details = await client.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, token).ConfigureAwait(true);
            return details.AssetId is { } found && found != Guid.Empty ? found : throw new InvalidOperationException("The item is empty.");
        }

        private static byte[] ToPng(byte[] texture)
        {
            var decoded = LocalImageDecoder.IsJpeg2000(texture)
                ? TextureImageService.DecodeWithOpenJpegPort(texture, 0)
                : LocalImageDecoder.Decode(texture);
            return PngEncoder.EncodeRgbaTopDown(decoded.Width, decoded.Height, decoded.Rgba);
        }

        private sealed record Job(InventoryItem Item, InventoryFileKind Kind, string Directory, string FileName, string Path);
    }
}
