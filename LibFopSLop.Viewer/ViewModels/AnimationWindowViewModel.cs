using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Play and stop one inventory animation on your avatar.</summary>
    public sealed class AnimationWindowViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private readonly ObjectItemTarget? _inObject;
        private InventoryItemDetails? _details;
        private string _status = "Loading animation…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isPlaying;
        private bool _isPlayingLocally;
        private string _creatorName = string.Empty;
        private string _ownerName = string.Empty;

        public AnimationWindowViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            _inObject = inObject;
            _itemId = itemId;
            _source = source;
            Title = name;
            PlayCommand = new AsyncRelayCommand(PlayAsync, () => CanControl && IsPlaying == false, ReportError);
            StopCommand = new AsyncRelayCommand(StopAsync, () => CanControl && IsPlaying, ReportError);
            StopAllCommand = new AsyncRelayCommand(StopAllAsync, () => CanControl && IsBusy == false, ReportError);
            PlayLocallyCommand = new AsyncRelayCommand(TogglePlayLocallyAsync, () => CanControl && IsBusy == false, ReportError);
            _owner.LocalAnimationChanged += OnLocalAnimationChanged;
            ViewCreatorCommand = new RelayCommand(ViewCreator, () => CanViewCreator);
            ViewOwnerCommand = new RelayCommand(ViewOwner, () => CanViewOwner);
        }

        public string Title { get; }
        public string ItemIdText => _itemId.ToString("D");
        public string AssetIdText => ShownAssetId.Text(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public bool CanCopyAssetId => ShownAssetId.MayCopy(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public string KindText => _details is null ? "Animation" : InventoryText.AssetKind(_details.Item.AssetType, _details.Item.InventoryType);
        public string CreatorText => string.IsNullOrWhiteSpace(_creatorName)
            ? FormatId(_details?.CreatorId)
            : _creatorName;
        public string OwnerText => string.IsNullOrWhiteSpace(_ownerName)
            ? FormatId(_details?.OwnerId)
            : _ownerName;
        public bool CanViewCreator => _details?.CreatorId is { } id && id != Guid.Empty;
        public bool CanViewOwner => _details?.OwnerId is { } id && id != Guid.Empty;
        public string CreatedText => _details?.CreatedAt is { } created ? created.LocalDateTime.ToString("g") : "Not reported";
        public bool CanControl => _details?.AssetId is { } id && id != Guid.Empty;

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

        public bool IsPlaying
        {
            get => _isPlaying;
            private set
            {
                if (SetProperty(ref _isPlaying, value))
                {
                    RaiseCommands();
                }
            }
        }

        /// <summary>Play Locally (llpreviewanim.cpp:86-127): a toggle that runs the motion on your avatar for this viewer only.</summary>
        public bool IsPlayingLocally
        {
            get => _isPlayingLocally;
            private set
            {
                if (SetProperty(ref _isPlayingLocally, value))
                {
                    OnPropertyChanged(nameof(PlayLocallyText));
                }
            }
        }

        public string PlayLocallyText => IsPlayingLocally ? "Stop local preview" : "Play locally";

        public AsyncRelayCommand PlayLocallyCommand { get; }
        public AsyncRelayCommand PlayCommand { get; }
        public AsyncRelayCommand StopCommand { get; }
        public AsyncRelayCommand StopAllCommand { get; }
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
            Status = "Loading animation…";
            try
            {
                _details = _inObject?.Details ?? await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                await ResolveCreatorOwnerAsync().ConfigureAwait(true);
                if (_details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    Status = "This animation has no asset yet.";
                    return;
                }

                var observed = client.Animations.GetObserved();
                IsPlaying = observed?.Animations.Any(signal => signal.Id == assetId) == true;
                IsPlayingLocally = _owner.IsLocalAnimationPlaying(assetId);
                Status = IsPlaying ? "This animation is currently signaled as playing." : "Animation loaded.";
                NotifyDetailsChanged();
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the animation.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task PlayAsync()
        {
            var client = _owner.Client;
            if (client is null || _details?.AssetId is not { } assetId)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Starting animation…";
            try
            {
                await client.Animations.StartAsync(assetId, _owner.SessionToken).ConfigureAwait(true);
                IsPlaying = true;
                Status = "Animation playing.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not start the animation.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task StopAsync()
        {
            var client = _owner.Client;
            if (client is null || _details?.AssetId is not { } assetId)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Stopping animation…";
            try
            {
                await client.Animations.StopAsync(assetId, _owner.SessionToken).ConfigureAwait(true);
                IsPlaying = false;
                Status = "Animation stopped.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not stop the animation.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task TogglePlayLocallyAsync()
        {
            if (_details?.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                return;
            }

            ErrorMessage = string.Empty;
            if (IsPlayingLocally)
            {
                _owner.StopLocalAnimation(assetId);
                IsPlayingLocally = false;
                Status = "Local preview stopped.";
                return;
            }

            try
            {
                var playTime = await _owner.PlayLocalAnimationAsync(assetId).ConfigureAwait(true);
                IsPlayingLocally = true;
                Status = playTime is { } seconds
                    ? $"Playing locally for {seconds:0.#} seconds. Only you can see it."
                    : "Playing locally until stopped. Only you can see it.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not play the animation locally.";
            }
        }

        private void OnLocalAnimationChanged(object? sender, Guid assetId)
        {
            if (_details?.AssetId == assetId)
            {
                IsPlayingLocally = _owner.IsLocalAnimationPlaying(assetId);
            }
        }

        /// <summary>Runs Play Inworld or Play Locally once the item has loaded, for the inventory menu entries.</summary>
        public async Task AutoPlayAsync(bool locally)
        {
            if (CanControl == false)
            {
                return;
            }

            if (locally)
            {
                if (IsPlayingLocally == false)
                {
                    await TogglePlayLocallyAsync().ConfigureAwait(true);
                }
            }
            else if (IsPlaying == false)
            {
                await PlayAsync().ConfigureAwait(true);
            }
        }

        /// <summary>
        /// LLPreviewAnim::onClose (llpreviewanim.cpp:190-199): closing the preview stops the motion locally and sends
        /// ANIM_REQUEST_STOP for it.
        /// </summary>
        public void Dispose()
        {
            _owner.LocalAnimationChanged -= OnLocalAnimationChanged;
            if (_details?.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                return;
            }

            _owner.StopLocalAnimation(assetId);
            if (IsPlaying && _owner.Client is { } client)
            {
                _ = StopOnCloseAsync(client, assetId);
            }
        }

        private async Task StopOnCloseAsync(SecondLifeClient client, Guid assetId)
        {
            try
            {
                await client.Animations.StopAsync(assetId, _owner.SessionToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The window is gone; a failed stop leaves the animation for Stop all or the next login.
            }
        }

        private async Task StopAllAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Stopping all animations…";
            try
            {
                await client.Animations.StopAllAsync(revokePermissions: false, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                IsPlaying = false;
                Status = "All animations stopped.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not stop animations.";
            }
            finally
            {
                IsBusy = false;
            }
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
            OnPropertyChanged(nameof(CanControl));
            ViewCreatorCommand.RaiseCanExecuteChanged();
            ViewOwnerCommand.RaiseCanExecuteChanged();
            RaiseCommands();
        }

        private void RaiseCommands()
        {
            PlayCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
            StopAllCommand.RaiseCanExecuteChanged();
            PlayLocallyCommand.RaiseCanExecuteChanged();
        }

        private static string FormatId(Guid? id)
        {
            return id is { } value && value != Guid.Empty ? value.ToString("D") : "Not reported";
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}
