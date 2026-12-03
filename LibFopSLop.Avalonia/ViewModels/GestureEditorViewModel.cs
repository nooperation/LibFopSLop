using System.Collections.ObjectModel;
using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One editable gesture step.</summary>
    public sealed class GestureStepViewModel : ObservableObject
    {
        private string _name = string.Empty;
        private string _assetIdText = string.Empty;
        private string _chatText = string.Empty;
        private string _waitSecondsText = "1";

        public GestureStepViewModel(GestureStepKind kind, uint flags = 0)
        {
            Kind = kind;
            Flags = flags;
        }

        public GestureStepKind Kind { get; }
        public uint Flags { get; }
        public bool IsAnimation => Kind == GestureStepKind.Animation;
        public bool IsSound => Kind == GestureStepKind.Sound;
        public bool IsChat => Kind == GestureStepKind.Chat;
        public bool IsWait => Kind == GestureStepKind.Wait;
        public string KindText => Kind switch
        {
            GestureStepKind.Animation => "Animation",
            GestureStepKind.Sound => "Sound",
            GestureStepKind.Chat => "Chat",
            GestureStepKind.Wait => "Wait",
            _ => "Step",
        };

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string AssetIdText
        {
            get => _assetIdText;
            set
            {
                if (SetProperty(ref _assetIdText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string ChatText
        {
            get => _chatText;
            set
            {
                if (SetProperty(ref _chatText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string WaitSecondsText
        {
            get => _waitSecondsText;
            set
            {
                if (SetProperty(ref _waitSecondsText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string Summary => Kind switch
        {
            GestureStepKind.Animation => $"Animation: {Display(Name)} {Display(AssetIdText)}",
            GestureStepKind.Sound => $"Sound: {Display(Name)} {Display(AssetIdText)}",
            GestureStepKind.Chat => $"Chat: {Display(ChatText)}",
            GestureStepKind.Wait => $"Wait: {Display(WaitSecondsText)} seconds",
            _ => KindText,
        };

        public GestureStep ToStep()
        {
            return Kind switch
            {
                GestureStepKind.Animation => new GestureAnimationStep(
                    Require(Name, "Animation name"), RequireAsset(AssetIdText), Flags),
                GestureStepKind.Sound => new GestureSoundStep(
                    Require(Name, "Sound name"), RequireAsset(AssetIdText), Flags),
                GestureStepKind.Chat => new GestureChatStep(Require(ChatText, "Chat text"), Flags),
                GestureStepKind.Wait => new GestureWaitStep(RequireWait(WaitSecondsText), Flags),
                _ => throw new InvalidOperationException("Unknown gesture step kind."),
            };
        }

        private static string Display(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "(not set)" : value.Trim();
        }

        private static string Require(string value, string label)
        {
            return string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException($"{label} is required.")
                : value.Trim();
        }

        private static Guid RequireAsset(string value)
        {
            if (Guid.TryParse(value.Trim(), out var id) == false || id == Guid.Empty)
            {
                throw new InvalidOperationException("Enter a valid asset UUID.");
            }

            return id;
        }

        private static float RequireWait(string value)
        {
            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) == false
                || float.IsFinite(seconds) == false
                || seconds < 0)
            {
                throw new InvalidOperationException("Wait seconds must be a non-negative number.");
            }

            return seconds;
        }
    }

    /// <summary>Reads, edits, and saves a personal gesture. Library gestures are read-only.</summary>
    public sealed class GestureEditorViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private readonly SoundPreviewService _preview = new();
        private GestureStepViewModel? _selectedStep;
        private string _title = string.Empty;
        private string _trigger = string.Empty;
        private string _replaceText = string.Empty;
        private string _status = "Loading gesture…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isPreviewingSound;
        private byte _key;
        private uint _mask;

        public GestureEditorViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source)
        {
            _owner = owner;
            _itemId = itemId;
            _source = source;
            _title = name;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave, ReportError);
            AddAnimationCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Animation)));
            AddSoundCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Sound)));
            AddChatCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Chat)));
            AddWaitCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Wait)));
            RemoveStepCommand = new RelayCommand(RemoveSelected, () => SelectedStep is not null);
            MoveStepUpCommand = new RelayCommand(() => MoveSelected(-1), () => CanMove(-1));
            MoveStepDownCommand = new RelayCommand(() => MoveSelected(1), () => CanMove(1));
            PreviewSoundCommand = new AsyncRelayCommand(
                PreviewSoundAsync,
                () => SelectedIsSound && IsBusy == false && IsPreviewingSound == false,
                ReportError);
            StopSoundPreviewCommand = new RelayCommand(StopSoundPreview, () => IsPreviewingSound);
            _preview.PlaybackStopped += OnPreviewStopped;
        }

        public string Title
        {
            get => _title;
            private set => SetProperty(ref _title, value);
        }

        public string ItemIdText => _itemId.ToString("D");
        public bool IsLibrary => _source == InventorySource.Library;
        public bool IsEditable => IsLibrary == false;
        public bool CanSave => IsEditable && IsBusy == false;
        public ObservableCollection<GestureStepViewModel> Steps { get; } = [];

        public GestureStepViewModel? SelectedStep
        {
            get => _selectedStep;
            set
            {
                if (SetProperty(ref _selectedStep, value))
                {
                    OnPropertyChanged(nameof(HasSelectedStep));
                    OnPropertyChanged(nameof(SelectedIsAnimation));
                    OnPropertyChanged(nameof(SelectedIsSound));
                    OnPropertyChanged(nameof(SelectedIsChat));
                    OnPropertyChanged(nameof(SelectedIsWait));
                    RaiseEditCommands();
                }
            }
        }

        public bool HasSelectedStep => SelectedStep is not null;
        public bool SelectedIsAnimation => SelectedStep?.IsAnimation == true;
        public bool SelectedIsSound => SelectedStep?.IsSound == true;
        public bool SelectedIsChat => SelectedStep?.IsChat == true;
        public bool SelectedIsWait => SelectedStep?.IsWait == true;
        public bool IsPreviewingSound
        {
            get => _isPreviewingSound;
            private set
            {
                if (SetProperty(ref _isPreviewingSound, value))
                {
                    RaisePreviewCommands();
                }
            }
        }

        public string Trigger
        {
            get => _trigger;
            set => SetProperty(ref _trigger, value);
        }

        public string ReplaceText
        {
            get => _replaceText;
            set => SetProperty(ref _replaceText, value);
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
                    OnPropertyChanged(nameof(CanSave));
                    SaveCommand.RaiseCanExecuteChanged();
                    RaisePreviewCommands();
                }
            }
        }

        public AsyncRelayCommand SaveCommand { get; }
        public RelayCommand AddAnimationCommand { get; }
        public RelayCommand AddSoundCommand { get; }
        public RelayCommand AddChatCommand { get; }
        public RelayCommand AddWaitCommand { get; }
        public RelayCommand RemoveStepCommand { get; }
        public RelayCommand MoveStepUpCommand { get; }
        public RelayCommand MoveStepDownCommand { get; }
        public AsyncRelayCommand PreviewSoundCommand { get; }
        public RelayCommand StopSoundPreviewCommand { get; }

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
            Status = "Loading gesture…";
            try
            {
                var details = await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                Title = details.Item.Name;
                GestureFile gesture;
                if (_source == InventorySource.Personal)
                {
                    var result = await client.Inventory.GetGestureAsync(_itemId, _owner.SessionToken).ConfigureAwait(true);
                    gesture = result.Gesture;
                }
                else
                {
                    if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                    {
                        throw new InvalidOperationException("GestureAssetUnavailable");
                    }

                    var bytes = await client.Inventory.GetInventoryAssetAsync(
                        _itemId,
                        InventorySource.Library,
                        ViewerAssetType.Gesture,
                        _owner.SessionToken).ConfigureAwait(true);
                    gesture = GestureCodec.Decode(bytes);
                }

                _key = gesture.Key;
                _mask = gesture.Mask;
                Trigger = gesture.Trigger;
                ReplaceText = gesture.ReplaceText;
                Steps.Clear();
                foreach (var step in gesture.Steps)
                {
                    Steps.Add(FromStep(step));
                }

                SelectedStep = Steps.FirstOrDefault();
                Status = IsLibrary
                    ? "Library gesture loaded read-only. Copy it to My Inventory to edit it."
                    : "Gesture loaded.";
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the gesture.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SaveAsync()
        {
            var client = _owner.Client;
            if (client is null || IsLibrary)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving gesture…";
            try
            {
                var steps = Steps.Select(step => step.ToStep()).ToArray();
                var gesture = new GestureFile(_key, _mask, Trigger.Trim(), ReplaceText, steps);
                await client.Inventory.SaveGestureAsync(_itemId, gesture, _owner.SessionToken).ConfigureAwait(true);
                Status = "Gesture saved.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not save the gesture.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Plays the selected sound step through the local audio device only. No in-world sound is
        /// triggered, so other residents never hear the preview.
        /// </summary>
        private async Task PreviewSoundAsync()
        {
            var step = SelectedStep;
            if (step is null || step.IsSound == false)
            {
                return;
            }

            if (Guid.TryParse(step.AssetIdText.Trim(), out var assetId) == false || assetId == Guid.Empty)
            {
                ErrorMessage = "Enter a valid sound asset UUID before previewing.";
                Status = "Sound preview unavailable.";
                return;
            }

            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Downloading the sound for local preview…";
            try
            {
                byte[] bytes;
                if (_owner.InventoryCache.TryGetItemByAssetId(assetId, out var soundItem, out var source))
                {
                    // Use the inventory item path first so an owned sound can use the authorized
                    // UDP transfer when the region does not grant ViewerAsset.
                    try
                    {
                        bytes = await client.Inventory
                            .GetInventoryAssetAsync(soundItem.Id, source, ViewerAssetType.Sound, _owner.SessionToken)
                            .ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        bytes = await client.Inventory
                            .GetSoundAsync(assetId, _owner.SessionToken)
                            .ConfigureAwait(true);
                    }
                }
                else
                {
                    // Gesture sounds often reference shared assets that are not in the agent's
                    // inventory; the public sound CDN makes those previewable.
                    bytes = await client.Inventory
                        .GetSoundAsync(assetId, _owner.SessionToken)
                        .ConfigureAwait(true);
                }

                _preview.Play(bytes);
                IsPreviewingSound = true;
                Status = "Previewing the selected sound locally. Only you can hear it.";
            }
            catch (Exception exception)
            {
                ErrorMessage = $"Local preview is unavailable: {ErrorText.Describe(exception)}";
                Status = "Could not preview the sound.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void StopSoundPreview()
        {
            _preview.Stop();
            IsPreviewingSound = false;
            Status = "Local sound preview stopped.";
        }

        private void OnPreviewStopped(object? sender, EventArgs e)
        {
            IsPreviewingSound = false;
            Status = "Local sound preview finished.";
        }

        private void AddStep(GestureStepViewModel step)
        {
            Steps.Add(step);
            SelectedStep = step;
        }

        private void RemoveSelected()
        {
            if (SelectedStep is not { } step)
            {
                return;
            }

            var index = Steps.IndexOf(step);
            Steps.Remove(step);
            SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(index, Steps.Count - 1)];
        }

        private bool CanMove(int delta)
        {
            if (SelectedStep is not { } step)
            {
                return false;
            }

            var target = Steps.IndexOf(step) + delta;
            return target >= 0 && target < Steps.Count;
        }

        private void MoveSelected(int delta)
        {
            if (SelectedStep is not { } step)
            {
                return;
            }

            var index = Steps.IndexOf(step);
            var target = index + delta;
            if (target < 0 || target >= Steps.Count)
            {
                return;
            }

            Steps.Move(index, target);
            SelectedStep = step;
            MoveStepUpCommand.RaiseCanExecuteChanged();
            MoveStepDownCommand.RaiseCanExecuteChanged();
        }

        private void RaiseEditCommands()
        {
            RemoveStepCommand.RaiseCanExecuteChanged();
            MoveStepUpCommand.RaiseCanExecuteChanged();
            MoveStepDownCommand.RaiseCanExecuteChanged();
            RaisePreviewCommands();
        }

        private void RaisePreviewCommands()
        {
            PreviewSoundCommand.RaiseCanExecuteChanged();
            StopSoundPreviewCommand.RaiseCanExecuteChanged();
        }

        private static GestureStepViewModel FromStep(GestureStep step)
        {
            return step switch
            {
                GestureAnimationStep animation => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    Name = animation.AnimationName,
                    AssetIdText = animation.AnimationAssetId.ToString("D"),
                },
                GestureSoundStep sound => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    Name = sound.SoundName,
                    AssetIdText = sound.SoundAssetId.ToString("D"),
                },
                GestureChatStep chat => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    ChatText = chat.ChatText,
                },
                GestureWaitStep wait => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    WaitSecondsText = wait.WaitSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                },
                _ => new GestureStepViewModel(step.Kind, step.Flags),
            };
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }

        public void Dispose()
        {
            _preview.PlaybackStopped -= OnPreviewStopped;
            _preview.Dispose();
        }
    }
}
