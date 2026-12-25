using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Puts poses in a row and makes an animation of them (<see cref="PoseAnimation"/>). The list outlives the window.</summary>
    public partial class AnimationMakerWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly Func<string?>? _poseName;
        private bool _filling;

        public AnimationMakerWindow()
        {
            InitializeComponent();
        }

        /// <param name="poseName">The name of the pose the avatar is held in, or null for one of the user's own making.</param>
        public AnimationMakerWindow(MainViewModel owner, Func<string?> poseName)
            : this()
        {
            _owner = owner;
            _poseName = poseName;
            StepList.ItemsSource = owner.AnimationSteps;
            StepList.SelectedIndex = owner.AnimationSteps.Count - 1;
            owner.PoseHoldsChanged += OnPoseHoldsChanged;
            Closed += (_, _) => owner.PoseHoldsChanged -= OnPoseHoldsChanged;
            Update();
        }

        private AnimationStep? Selected => StepList.SelectedItem as AnimationStep;

        private PoseStep[] Steps => _owner is null ? [] : [.. _owner.AnimationSteps.Select(static step => step.Step)];

        private void OnPoseHoldsChanged(object? sender, EventArgs e) => Update();

        private void Update()
        {
            if (_owner is null)
            {
                return;
            }

            var count = _owner.AnimationSteps.Count;
            var isHeld = _owner.PoseHoldOf(_owner.SelfId) is not null;
            AddButton.IsEnabled = isHeld && count < PoseAnimation.MaximumSteps;
            ReplaceButton.IsEnabled = isHeld && Selected is not null;
            ShowButton.IsEnabled = Selected is not null;
            RemoveButton.IsEnabled = Selected is not null;
            UpButton.IsEnabled = StepList.SelectedIndex > 0;
            DownButton.IsEnabled = Selected is not null && StepList.SelectedIndex < count - 1;
            TimePanel.IsEnabled = Selected is not null;
            BackBox.IsVisible = count > 1;
            ContinueButton.IsEnabled = count > 0;
            _filling = true;
            MoveBox.Value = Selected?.MoveSeconds;
            StayBox.Value = Selected?.StaySeconds;
            _filling = false;
            StatusText.Text = count == 0 ? (isHeld ? string.Empty : "Choose a pose for yourself in the other window first.")
                : count == 1 ? "A pose that stays."
                : $"{count} poses, {PoseAnimation.DurationOf(Steps, BackBox.IsChecked == true):0.##} seconds.";
        }

        private AvatarPoseHold? CopyOfPose() => _owner?.PoseHoldOf(_owner.SelfId)?.Copy();

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _poseName is not null && CopyOfPose() is { } pose)
            {
                var step = new AnimationStep(_poseName() ?? "My pose", pose);
                _owner.AnimationSteps.Insert(StepList.SelectedIndex + 1, step);
                StepList.SelectedItem = step;
                Update();
            }
        }

        private void OnReplaceClick(object? sender, RoutedEventArgs e)
        {
            if (_poseName is not null && Selected is { } step && CopyOfPose() is { } pose)
            {
                step.Replace(_poseName() ?? step.Name, pose);
                Update();
            }
        }

        private void OnShowClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } step)
            {
                _owner.HoldAvatarPose(_owner.SelfId, step.Pose.Copy());
            }
        }

        private void OnUpClick(object? sender, RoutedEventArgs e) => MoveStep(-1);

        private void OnDownClick(object? sender, RoutedEventArgs e) => MoveStep(1);

        private void MoveStep(int by)
        {
            var from = StepList.SelectedIndex;
            if (_owner is null || from < 0 || from + by < 0 || from + by >= _owner.AnimationSteps.Count)
            {
                return;
            }

            _owner.AnimationSteps.Move(from, from + by);
            StepList.SelectedIndex = from + by;
            Update();
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            var index = StepList.SelectedIndex;
            if (_owner is not null && index >= 0)
            {
                _owner.AnimationSteps.RemoveAt(index);
                StepList.SelectedIndex = Math.Min(index, _owner.AnimationSteps.Count - 1);
                Update();
            }
        }

        private void OnStepSelected(object? sender, SelectionChangedEventArgs e) => Update();

        private void OnChoiceChanged(object? sender, RoutedEventArgs e) => Update();

        private void OnTimeChanged(object? sender, NumericUpDownValueChangedEventArgs e)
        {
            if (_filling || Selected is not { } step)
            {
                return;
            }

            step.MoveSeconds = MoveBox.Value ?? step.MoveSeconds;
            step.StaySeconds = StayBox.Value ?? step.StaySeconds;
            Update();
        }

        private void OnContinueClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _owner.AnimationSteps.Count == 0)
            {
                return;
            }

            try
            {
                var goesBack = _owner.AnimationSteps.Count > 1 && BackBox.IsChecked == true;
                var data = PoseAnimation.Write(SecondLifeAvatarGeometryBuilder.Skeleton, Steps, goesBack, TurnedBox.IsChecked == true);
                var name = _owner.AnimationSteps.Count == 1 ? _owner.AnimationSteps[0].Name : "My animation";
                new AnimationFileWindow(AnimationFileViewModel.FromPoses(_owner, name, data)).Show(this);
            }
            catch (InvalidDataException exception)
            {
                StatusText.Text = exception.Message;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
