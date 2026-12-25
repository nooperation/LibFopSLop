using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A pose in the list of an animation that is being made.</summary>
    public sealed class AnimationStep(string name, AvatarPoseHold pose) : ObservableObject
    {
        public const decimal LongestTime = 60;

        private AvatarPoseHold _pose = pose;
        private string _name = name;
        private decimal _moveSeconds = 0.5m;
        private decimal _staySeconds = 1m;

        public string Name => _name;

        /// <summary>A copy of its own, which turning the avatar's joints does not change.</summary>
        public AvatarPoseHold Pose => _pose;

        public decimal MoveSeconds
        {
            get => _moveSeconds;
            set
            {
                if (SetProperty(ref _moveSeconds, Math.Clamp(value, 0.1m, LongestTime)))
                {
                    OnPropertyChanged(nameof(TimeText));
                }
            }
        }

        public decimal StaySeconds
        {
            get => _staySeconds;
            set
            {
                if (SetProperty(ref _staySeconds, Math.Clamp(value, 0m, LongestTime)))
                {
                    OnPropertyChanged(nameof(TimeText));
                }
            }
        }

        public string TimeText => $"{MoveSeconds:0.##} s to get there, stays {StaySeconds:0.##} s";

        public PoseStep Step => new(_pose, (float)MoveSeconds, (float)StaySeconds);

        public void Replace(string name, AvatarPoseHold pose)
        {
            _name = name;
            _pose = pose;
            OnPropertyChanged(nameof(Name));
        }

        public override string ToString() => $"{Name}, {TimeText}";
    }
}
