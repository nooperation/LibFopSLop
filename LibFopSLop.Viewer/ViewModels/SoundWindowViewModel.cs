using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Properties, in-world playback, and local preview for one inventory sound.</summary>
    public sealed class SoundWindowViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private readonly ObjectItemTarget? _inObject;
        private readonly SoundPreviewService _preview = new();
        private InventoryItemDetails? _details;
        private byte[]? _bytes;
        private string _status = "Loading sound…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isPreviewing;
        private string _durationText = "Not reported";
        private string _formatText = "Not reported";
        private string _creatorName = string.Empty;
        private string _ownerName = string.Empty;

        public SoundWindowViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            _inObject = inObject;
            _itemId = itemId;
            _source = source;
            Title = name;
            PlayInWorldCommand = new AsyncRelayCommand(PlayInWorldAsync, () => CanPlayInWorld, ReportError);
            PreviewLocalCommand = new AsyncRelayCommand(PreviewLocalAsync, () => CanPreviewLocally && IsPreviewing == false, ReportError);
            StopPreviewCommand = new RelayCommand(StopPreview, () => IsPreviewing);
            ViewCreatorCommand = new RelayCommand(ViewCreator, () => CanViewCreator);
            ViewOwnerCommand = new RelayCommand(ViewOwner, () => CanViewOwner);
            _preview.PlaybackStopped += OnPlaybackStopped;
        }

        public string Title { get; }
        public string ItemIdText => _itemId.ToString("D");
        public string AssetIdText => ShownAssetId.Text(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public bool CanCopyAssetId => ShownAssetId.MayCopy(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public string KindText => _details is null ? "Sound" : InventoryText.AssetKind(_details.Item.AssetType, _details.Item.InventoryType);
        public string CreatorText => string.IsNullOrWhiteSpace(_creatorName)
            ? FormatId(_details?.CreatorId)
            : _creatorName;
        public string OwnerText => string.IsNullOrWhiteSpace(_ownerName)
            ? FormatId(_details?.OwnerId)
            : _ownerName;
        public bool CanViewCreator => _details?.CreatorId is { } id && id != Guid.Empty;
        public bool CanViewOwner => _details?.OwnerId is { } id && id != Guid.Empty;
        public string CreatedText => _details?.CreatedAt is { } created ? created.LocalDateTime.ToString("g") : "Not reported";
        public string SizeText => _bytes is null ? "Not reported" : $"{_bytes.Length / 1024.0:0} KiB";
        public string DurationText => _durationText;
        public string FormatText => _formatText;
        public bool CanPlayInWorld => _details?.AssetId is { } id && id != Guid.Empty;
        public bool CanPreviewLocally => _bytes is not null;
        public bool IsLibrary => _source == InventorySource.Library;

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
                    RaiseCommands();
                }
            }
        }

        public bool IsPreviewing
        {
            get => _isPreviewing;
            private set
            {
                if (SetProperty(ref _isPreviewing, value))
                {
                    RaiseCommands();
                }
            }
        }

        public AsyncRelayCommand PlayInWorldCommand { get; }
        public AsyncRelayCommand PreviewLocalCommand { get; }
        public RelayCommand StopPreviewCommand { get; }
        public RelayCommand ViewCreatorCommand { get; }
        public RelayCommand ViewOwnerCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading sound…";
            try
            {
                _details = _inObject?.Details ?? await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                await ResolveCreatorOwnerAsync().ConfigureAwait(true);
                if (_details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    Status = "This sound has no asset yet.";
                    NotifyDetailsChanged();
                    return;
                }

                NotifyDetailsChanged();
                try
                {
                    _bytes = _inObject is null
                        ? await client.Inventory.GetInventoryAssetAsync(_itemId, _source, ViewerAssetType.Sound, _owner.SessionToken).ConfigureAwait(true)
                        : await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Sound, _owner.SessionToken).ConfigureAwait(true);
                    var info = SoundPreviewService.ReadInfo(_bytes);
                    _durationText = info.Duration.TotalSeconds < 0.1
                        ? "Unknown duration"
                        : $"{info.Duration.TotalSeconds:0.0} seconds";
                    _formatText = $"{info.SampleRate} Hz, {info.Channels} channel{(info.Channels == 1 ? string.Empty : "s")}";
                    Status = "Sound loaded.";
                }
                catch (Exception exception)
                {
                    _durationText = "Unknown duration";
                    _formatText = "Not an Ogg Vorbis stream this viewer can inspect";
                    ErrorMessage = $"Sound properties loaded, but local preview is unavailable: {ErrorText.Describe(exception)}";
                    Status = "Sound properties loaded.";
                }

                NotifyDetailsChanged();
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the sound.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task PlayInWorldAsync()
        {
            var client = _owner.Client;
            if (client is null || _details?.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                return;
            }

            try
            {
                await client.Sounds.TriggerAsync(assetId, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                Status = "Played the sound at your avatar. Nearby residents can hear it.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not play the sound in world.";
            }
        }

        private Task PreviewLocalAsync()
        {
            if (_bytes is null)
            {
                return Task.CompletedTask;
            }

            try
            {
                _preview.Play(_bytes);
                IsPreviewing = true;
                Status = "Previewing locally. Only you can hear it.";
            }
            catch (Exception exception)
            {
                ErrorMessage = $"Local preview is unavailable: {exception.Message}";
            }

            return Task.CompletedTask;
        }

        private void StopPreview()
        {
            _preview.Stop();
            IsPreviewing = false;
            Status = "Local preview stopped.";
        }

        private void OnPlaybackStopped(object? sender, EventArgs e)
        {
            IsPreviewing = false;
            Status = "Local preview finished.";
        }

        private async Task ResolveCreatorOwnerAsync()
        {
            if (_details is null)
            {
                return;
            }

            var ids = new[] { _details.CreatorId ?? Guid.Empty, _details.OwnerId ?? Guid.Empty }
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var names = await _owner.ResolveResidentNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
            if (_details.CreatorId is { } creatorId && names.TryGetValue(creatorId, out var creatorName))
            {
                _creatorName = creatorName;
            }

            if (_details.OwnerId is { } ownerId && names.TryGetValue(ownerId, out var ownerName))
            {
                _ownerName = ownerName;
            }

            OnPropertyChanged(nameof(CreatorText));
            OnPropertyChanged(nameof(OwnerText));
            ViewCreatorCommand.RaiseCanExecuteChanged();
            ViewOwnerCommand.RaiseCanExecuteChanged();
        }

        private void ViewCreator()
        {
            if (_details?.CreatorId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, CreatorText);
            }
        }

        private void ViewOwner()
        {
            if (_details?.OwnerId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, OwnerText);
            }
        }

        private void NotifyDetailsChanged()
        {
            OnPropertyChanged(nameof(AssetIdText));
            OnPropertyChanged(nameof(CanCopyAssetId));
            OnPropertyChanged(nameof(KindText));
            OnPropertyChanged(nameof(CreatorText));
            OnPropertyChanged(nameof(OwnerText));
            OnPropertyChanged(nameof(CanViewCreator));
            OnPropertyChanged(nameof(CanViewOwner));
            OnPropertyChanged(nameof(CreatedText));
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(FormatText));
            OnPropertyChanged(nameof(CanPlayInWorld));
            OnPropertyChanged(nameof(CanPreviewLocally));
            ViewCreatorCommand.RaiseCanExecuteChanged();
            ViewOwnerCommand.RaiseCanExecuteChanged();
            RaiseCommands();
        }

        private void RaiseCommands()
        {
            PlayInWorldCommand.RaiseCanExecuteChanged();
            PreviewLocalCommand.RaiseCanExecuteChanged();
            StopPreviewCommand.RaiseCanExecuteChanged();
        }

        private static string FormatId(Guid? id)
        {
            return id is { } value && value != Guid.Empty ? value.ToString("D") : "Not reported";
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }

        public void Dispose()
        {
            _preview.PlaybackStopped -= OnPlaybackStopped;
            _preview.Dispose();
        }
    }
}
