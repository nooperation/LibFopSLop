using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// An animation from a .bvh or .anim file: its settings, a try on the own avatar that only this viewer shows, and the
    /// upload (LLFloaterBvhPreview, which takes .bvh alone and shows a dummy).
    /// </summary>
    public sealed class AnimationFileViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly AnimationFile _original;
        private AnimationFile _file;
        private readonly string _note;
        private decimal _speed = 100;
        private bool _isMirrored;
        private Guid _tryId;
        private string _name;
        private string _description = string.Empty;
        private string _status = string.Empty;
        private string _errorMessage = string.Empty;
        private int _priority;
        private int _handPose;
        private int _emote;
        private bool _loop;
        private bool _alone = true;
        private bool _isBusy;
        private decimal _loopIn;
        private decimal _loopOut;
        private decimal _easeIn;
        private decimal _easeOut;

        private AnimationFileViewModel(MainViewModel owner, string fileName, AnimationFile file, string note)
        {
            _owner = owner;
            _file = file;
            _original = file;
            _note = note;
            FileName = fileName;
            _name = BulkUploadPlanner.SanitizeAssetName(Path.GetFileNameWithoutExtension(fileName));
            var settings = file.Settings;
            _priority = Math.Clamp(settings.Priority, 0, AnimationFile.HighestPriority);
            _loop = settings.Loop;
            _loopIn = Percent(settings.LoopIn);
            _loopOut = settings.LoopOut > 0 ? Percent(settings.LoopOut) : 100;
            _easeIn = Seconds(settings.EaseIn);
            _easeOut = Seconds(settings.EaseOut);
            _handPose = (int)Math.Min(settings.HandPose, (uint)HandPoses.Count - 1);
            _emote = Math.Max(0, AnimationFile.Emotes.Select(static emote => emote.Name).ToList().IndexOf(settings.Emote));
            TryCommand = new AsyncRelayCommand(ToggleTryAsync, () => IsBusy == false, ReportError);
            UploadCommand = new AsyncRelayCommand(UploadAsync, () => IsBusy == false && Name.Trim().Length > 0, ReportError);
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => IsBusy == false, ReportError);
            _owner.LocalAnimationChanged += OnLocalAnimationChanged;
        }

        /// <exception cref="BvhException">The .bvh file cannot be used; the message says why.</exception>
        /// <exception cref="InvalidDataException">The .anim file cannot be used.</exception>
        public static async Task<AnimationFileViewModel> OpenAsync(MainViewModel owner, string path)
        {
            var (file, note) = await Task.Run(() =>
            {
                if (string.Equals(Path.GetExtension(path), ".bvh", StringComparison.OrdinalIgnoreCase) == false)
                {
                    return (AnimationFile.Read(File.ReadAllBytes(path)), string.Empty);
                }

                var result = BvhReader.Read(File.ReadAllText(path), SecondLifeSkeleton.LoadDefault());
                var left = result.SkippedJoints.Count == 0 ? string.Empty
                    : $" Left out, because an avatar has no such joint: {string.Join(", ", result.SkippedJoints.Take(8))}{(result.SkippedJoints.Count > 8 ? " and others" : string.Empty)}.";
                return (AnimationFile.Read(result.Animation), left);
            }).ConfigureAwait(true);
            DiagnosticsHub.Record("animation-file", "Opened.", new { file = Path.GetFileName(path), file.Duration, file.JointCount, file.KeyCount, file.Settings, note });
            return new AnimationFileViewModel(owner, Path.GetFileName(path), file, note);
        }

        /// <summary>An animation made of poses (<see cref="PoseAnimation"/>).</summary>
        /// <exception cref="InvalidDataException">The data cannot be played.</exception>
        public static AnimationFileViewModel FromPoses(MainViewModel owner, string name, byte[] data)
        {
            var file = AnimationFile.Read(data);
            DiagnosticsHub.Record("animation-file", "Made of poses.", new { name, bytes = data.Length, file.Duration, file.JointCount, file.KeyCount, file.Settings });
            return new AnimationFileViewModel(owner, name, file, string.Empty);
        }

        public static IReadOnlyList<string> Priorities { get; } = ["0 (lowest)", "1", "2", "3", "4 (highest)"];

        public static IReadOnlyList<string> HandPoses { get; } =
            [.. SecondLifeAnimation.HandPoseNames.Select(static name => char.ToUpperInvariant(name[0]) + name[1..].Replace('_', ' '))];

        public static IReadOnlyList<string> Emotes { get; } = [.. AnimationFile.Emotes.Select(static emote => emote.Label)];

        public string FileName { get; }

        public string Facts => $"{_file.Duration:0.##} {(MathF.Abs(_file.Duration - 1) < 0.005f ? "second" : "seconds")}, {(_file.JointCount == 1 ? "1 joint" : $"{_file.JointCount} joints")}, {_file.KeyCount:N0} keys.{_note}";

        /// <summary>In percent; 200 plays it in half the time.</summary>
        public decimal Speed
        {
            get => _speed;
            set
            {
                var speed = Math.Clamp(value, SlowestSpeed, FastestSpeed);
                if (speed != _speed && ChangeFile(_isMirrored, speed))
                {
                    _speed = speed;
                }

                OnPropertyChanged();
            }
        }

        public const decimal SlowestSpeed = 10;
        public const decimal FastestSpeed = 1000;

        public bool IsMirrored
        {
            get => _isMirrored;
            set
            {
                if (value != _isMirrored && ChangeFile(value, _speed))
                {
                    _isMirrored = value;
                    HandPose = (int)AnimationFile.MirrorHandPose((uint)HandPose);
                }

                OnPropertyChanged();
            }
        }

        /// <summary>From the original each time, so that nothing gets lost by going back and forth.</summary>
        private bool ChangeFile(bool mirrored, decimal speed)
        {
            ErrorMessage = string.Empty;
            try
            {
                _file = mirrored || speed != 100 ? _original.Change(mirrored, (float)speed / 100) : _original;
            }
            catch (InvalidDataException exception)
            {
                ReportError(exception);
                return false;
            }

            OnPropertyChanged(nameof(Facts));
            if (IsTrying)
            {
                _ = RestartTryAsync();
            }

            return true;
        }

        /// <summary>Assigned by the window: asks where to save, null when called off.</summary>
        public Func<string, Task<string?>>? SaveRequested { get; set; }

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    UploadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string Description { get => _description; set => SetProperty(ref _description, value ?? string.Empty); }

        public int Priority { get => _priority; set => Change(ref _priority, Math.Clamp(value, 0, AnimationFile.HighestPriority)); }

        public bool Loop { get => _loop; set => Change(ref _loop, value); }

        /// <summary>The try leaves out what worn things and seats play.</summary>
        public bool Alone { get => _alone; set => Change(ref _alone, value); }

        /// <summary>Where the loop begins and ends, in percent of the length.</summary>
        public decimal LoopIn { get => _loopIn; set => Change(ref _loopIn, Math.Clamp(value, 0, 100)); }

        public decimal LoopOut { get => _loopOut; set => Change(ref _loopOut, Math.Clamp(value, 0, 100)); }

        public decimal EaseIn { get => _easeIn; set => Change(ref _easeIn, Math.Clamp(value, 0, 10)); }

        public decimal EaseOut { get => _easeOut; set => Change(ref _easeOut, Math.Clamp(value, 0, 10)); }

        public int HandPose { get => _handPose; set => Change(ref _handPose, Math.Clamp(value, 0, HandPoses.Count - 1)); }

        public int Emote { get => _emote; set => Change(ref _emote, Math.Clamp(value, 0, Emotes.Count - 1)); }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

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
                    TryCommand.RaiseCanExecuteChanged();
                    UploadCommand.RaiseCanExecuteChanged();
                    SaveCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsTrying => _tryId != Guid.Empty;

        public string TryText => IsTrying ? "Stop" : "Try on my avatar";

        public string UploadText => _owner.Client?.Uploads.Benefits?.AnimationUploadCost is { } cost ? $"Upload (L${cost:N0})" : "Upload";

        public AsyncRelayCommand TryCommand { get; }

        public AsyncRelayCommand UploadCommand { get; }

        public AsyncRelayCommand SaveCommand { get; }

        internal byte[] Build() => _file.With(new AnimationSettings(
            Priority,
            Loop,
            (float)LoopIn / 100 * _file.Duration,
            (float)LoopOut / 100 * _file.Duration,
            (float)EaseIn,
            (float)EaseOut,
            (uint)HandPose,
            AnimationFile.Emotes[Emote].Name));

        private decimal Percent(float seconds) => _file.Duration > 0 ? Math.Round((decimal)Math.Clamp(seconds / _file.Duration * 100, 0, 100), 1) : 0;

        private static decimal Seconds(float seconds) => Math.Round((decimal)Math.Clamp(seconds, 0, 10), 2);

        /// <summary>A changed setting shows at once on the avatar while the animation is being tried.</summary>
        private void Change<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (SetProperty(ref field, value, name) && IsTrying)
            {
                _ = RestartTryAsync();
            }
        }

        private async Task RestartTryAsync()
        {
            try
            {
                StopTry();
                await StartTryAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ToggleTryAsync()
        {
            ErrorMessage = string.Empty;
            if (IsTrying)
            {
                StopTry();
                Status = string.Empty;
                return;
            }

            await StartTryAsync().ConfigureAwait(true);
        }

        private async Task StartTryAsync()
        {
            var id = Guid.NewGuid();
            _tryId = id;
            var seconds = await _owner.TryAnimationAsync(id, SecondLifeAnimation.Load(Build()), Alone).ConfigureAwait(true);
            Status = seconds is null ? "Playing until stopped. Only you can see it." : "Playing once. Only you can see it.";
            RaiseTrying();
        }

        private void StopTry()
        {
            var id = _tryId;
            _tryId = Guid.Empty;
            if (id != Guid.Empty)
            {
                _owner.StopLocalAnimation(id);
            }

            RaiseTrying();
        }

        private void OnLocalAnimationChanged(object? sender, Guid id)
        {
            if (id == _tryId && _owner.IsLocalAnimationPlaying(id) == false)
            {
                _tryId = Guid.Empty;
                Status = string.Empty;
                RaiseTrying();
            }
        }

        private void RaiseTrying()
        {
            OnPropertyChanged(nameof(IsTrying));
            OnPropertyChanged(nameof(TryText));
        }

        private async Task SaveAsync()
        {
            if (SaveRequested is null || await SaveRequested(Name.Trim() + ".anim").ConfigureAwait(true) is not { } path)
            {
                return;
            }

            ErrorMessage = string.Empty;
            await File.WriteAllBytesAsync(path, Build()).ConfigureAwait(true);
            Status = $"Saved as {Path.GetFileName(path)}.";
        }

        private async Task UploadAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            ErrorMessage = string.Empty;
            var data = Build();
            var name = Name.Trim();
            var price = client.Uploads.Benefits?.AnimationUploadCost is { } cost ? $"It costs L${cost:N0}." : "The grid did not say what it costs.";
            if (await confirm("Upload this animation?", $"\"{name}\" ({data.Length:N0} bytes) will be put in your inventory. {price}").ConfigureAwait(true) == false)
            {
                return;
            }

            IsBusy = true;
            Status = "Uploading…";
            try
            {
                var permissions = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads).ToUploadPermissions();
                var result = await client.Uploads.UploadAnimationAsync(data, name, Description.Trim(), cancellationToken: _owner.SessionToken, permissions: permissions).ConfigureAwait(true);
                Status = $"\"{name}\" is in your inventory. It cost L${result.UploadPrice:N0}.";
                DiagnosticsHub.Record("animation-file", "Uploaded.", new { name, bytes = data.Length, result.ItemId, result.UploadPrice });
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception)
            {
                Status = string.Empty;
                throw;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }

        public void Dispose()
        {
            _owner.LocalAnimationChanged -= OnLocalAnimationChanged;
            StopTry();
        }
    }
}
