using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Play and stop one inventory animation on your avatar.</summary>
    public sealed class AnimationWindowViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private InventoryItemDetails? _details;
        private string _status = "Loading animation…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isPlaying;
        private string _creatorName = string.Empty;
        private string _ownerName = string.Empty;

        public AnimationWindowViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source)
        {
            _owner = owner;
            _itemId = itemId;
            _source = source;
            Title = name;
            PlayCommand = new AsyncRelayCommand(PlayAsync, () => CanControl && IsPlaying == false, ReportError);
            StopCommand = new AsyncRelayCommand(StopAsync, () => CanControl && IsPlaying, ReportError);
            StopAllCommand = new AsyncRelayCommand(StopAllAsync, () => CanControl && IsBusy == false, ReportError);
            ViewCreatorCommand = new RelayCommand(ViewCreator, () => CanViewCreator);
            ViewOwnerCommand = new RelayCommand(ViewOwner, () => CanViewOwner);
        }

        public string Title { get; }
        public string ItemIdText => _itemId.ToString("D");
        public string AssetIdText => _details?.AssetId is { } asset && asset != Guid.Empty ? asset.ToString("D") : "Not reported";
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
                _details = await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                await ResolveCreatorOwnerAsync().ConfigureAwait(true);
                if (_details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    Status = "This animation has no asset yet.";
                    return;
                }

                var observed = client.Animations.GetObserved();
                IsPlaying = observed?.Animations.Any(signal => signal.Id == assetId) == true;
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
