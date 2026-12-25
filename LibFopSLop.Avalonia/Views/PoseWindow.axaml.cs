using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Someone who can be posed.</summary>
    public sealed record PosePerson(Guid Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>A pose in the list.</summary>
    public sealed record PoseRow(string Name, SavedAvatarPose Pose, bool IsOwn)
    {
        public override string ToString() => Name;
    }

    /// <summary>A joint in the list; one that is turned stands out.</summary>
    public sealed record PoseJointRow(string Joint, string Name, bool IsTurned)
    {
        public FontWeight Weight => IsTurned ? FontWeight.SemiBold : FontWeight.Normal;

        public string Spoken => IsTurned ? $"{Name}, turned" : Name;

        public override string ToString() => Spoken;
    }

    /// <summary>Holds avatars in poses on this screen and turns their joints (<see cref="AvatarPoseHold"/>).</summary>
    public partial class PoseWindow : Window
    {
        private readonly MainViewModel? _owner;
        private AvatarPoseStore _store = new();
        private bool _filling;
        private bool _holding;

        public PoseWindow()
        {
            InitializeComponent();
        }

        public PoseWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            FillPersons();
            GroupBox.ItemsSource = PoseJoints.Groups;
            GroupBox.SelectedIndex = 0;
            foreach (var slider in new[] { XSlider, YSlider, ZSlider })
            {
                slider.PropertyChanged += (_, e) =>
                {
                    if (e.Property == RangeBase.ValueProperty)
                    {
                        TurnJoint();
                    }
                };
            }

            HeightSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == RangeBase.ValueProperty && _filling == false && Hold is { } hold)
                {
                    hold.SetHeight((float)HeightSlider.Value);
                    Update();
                }
            };
            Opened += async (_, _) =>
            {
                _store = await owner.LoadPosesAsync();
                FillPoses();
            };
            Closed += (_, _) =>
            {
                owner.PoseHoldsChanged -= OnPoseHoldsChanged;
                owner.ReleaseAvatarPoses();
            };
            owner.PoseHoldsChanged += OnPoseHoldsChanged;
            FillPoses();
            Update();
        }

        /// <summary>Also raised by the window that makes an animation, and by trying one.</summary>
        private void OnPoseHoldsChanged(object? sender, EventArgs e)
        {
            if (_holding == false)
            {
                _filling = true;
                PoseList.SelectedItem = null;
                _filling = false;
            }

            Update();
        }

        private PosePerson? Person => PersonBox.SelectedItem as PosePerson;

        private AvatarPoseHold? Hold => Person is { } person ? _owner?.PoseHoldOf(person.Id) : null;

        private string? Joint => (JointList.SelectedItem as PoseJointRow)?.Joint;

        private void FillPersons()
        {
            if (_owner is null)
            {
                return;
            }

            var chosen = Person?.Id ?? _owner.SelfId;
            var people = _owner.NearbyAvatars.Where(person => person.AgentId != _owner.SelfId)
                .Select(static person => new PosePerson(person.AgentId, person.FormattedName))
                .Prepend(new PosePerson(_owner.SelfId, "Myself"))
                .ToArray();
            _filling = true;
            PersonBox.ItemsSource = people;
            PersonBox.SelectedItem = people.FirstOrDefault(person => person.Id == chosen) ?? people[0];
            _filling = false;
        }

        private void FillPoses()
        {
            var selected = (PoseList.SelectedItem as PoseRow)?.Name;
            var rows = AvatarPoseStore.BuiltIn.Select(static pose => new PoseRow(pose.Name, pose, false))
                .Concat(_store.Poses.Select(static pose => new PoseRow(pose.Name, pose, true)))
                .ToArray();
            _filling = true;
            PoseList.ItemsSource = rows;
            PoseList.SelectedItem = rows.LastOrDefault(row => row.Name == selected);
            _filling = false;
        }

        private void FillJoints()
        {
            var selected = Joint;
            var hold = Hold;
            var rows = PoseJoints.InGroup(SecondLifeAvatarGeometryBuilder.Skeleton, GroupBox.SelectedItem as string ?? string.Empty)
                .Select(joint => new PoseJointRow(joint, PoseJoints.NameOf(joint), hold?.Turns.ContainsKey(joint) == true))
                .ToArray();
            if (JointList.ItemsSource is IEnumerable<PoseJointRow> shown && shown.SequenceEqual(rows))
            {
                return;
            }

            var filling = _filling;
            _filling = true;
            JointList.ItemsSource = rows;
            JointList.SelectedItem = rows.FirstOrDefault(row => row.Joint == selected) ?? rows.FirstOrDefault();
            _filling = filling;
        }

        /// <summary>Shows the state of the chosen person and joint.</summary>
        private void Update()
        {
            FillJoints();
            var hold = Hold;
            var turn = Joint is { } joint && hold is not null ? hold.TurnOf(joint) : new JointTurn(0f, 0f, 0f);
            _filling = true;
            XSlider.Value = turn.X;
            YSlider.Value = turn.Y;
            ZSlider.Value = turn.Z;
            HeightSlider.Value = hold?.Height ?? 0f;
            _filling = false;
            XText.Text = $"{turn.X:0}°";
            YText.Text = $"{turn.Y:0}°";
            ZText.Text = $"{turn.Z:0}°";
            HeightText.Text = $"{hold?.Height ?? 0f:0.00} m";
            JointPanel.IsEnabled = hold is not null;
            ReleaseButton.IsEnabled = hold is not null;
            ResetButton.IsEnabled = turn.IsNone == false;
            BothBox.IsVisible = Joint is { } side && PoseJoints.OtherSide(side) is not null;
            KeepButton.IsEnabled = hold is not null && (hold.Turns.Count > 0 || hold.Height != 0f);
            DeleteButton.IsEnabled = PoseList.SelectedItem is PoseRow { IsOwn: true };
            StatusText.Text = Person is not { } person ? string.Empty
                : hold is null ? "Choose a pose, or hold the avatar as it is now."
                : person.Id == _owner?.SelfId ? "You are held. Others see you move as before."
                : $"{person.Name} is held on your screen.";
        }

        private AvatarPoseHold? HoldPerson(bool asItIs)
        {
            if (_owner is null || Person is not { } person || person.Id == Guid.Empty)
            {
                return null;
            }

            _holding = true;
            var hold = _owner.HoldAvatarPose(person.Id, asItIs);
            _holding = false;
            return hold;
        }

        private void TurnJoint()
        {
            if (_filling || Hold is not { } hold || Joint is not { } joint)
            {
                return;
            }

            Turn(hold, joint, new JointTurn((float)XSlider.Value, (float)YSlider.Value, (float)ZSlider.Value));
        }

        private void Turn(AvatarPoseHold hold, string joint, JointTurn turn)
        {
            hold.Turn(joint, turn);
            if (BothBox.IsChecked == true && PoseJoints.OtherSide(joint) is { } other)
            {
                hold.Turn(other, turn.Mirror());
            }

            Update();
        }

        private void OnPersonsOpened(object? sender, EventArgs e) => FillPersons();

        private void OnPersonSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_filling == false)
            {
                _filling = true;
                PoseList.SelectedItem = null;
                _filling = false;
                Update();
            }
        }

        private void OnFreezeClick(object? sender, RoutedEventArgs e)
        {
            _filling = true;
            PoseList.SelectedItem = null;
            _filling = false;
            HoldPerson(asItIs: true);
            Update();
        }

        private void OnReleaseClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Person is { } person)
            {
                _owner.ReleaseAvatarPose(person.Id);
            }

            _filling = true;
            PoseList.SelectedItem = null;
            _filling = false;
            Update();
        }

        private void OnPoseSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_filling || PoseList.SelectedItem is not PoseRow row)
            {
                return;
            }

            HoldPerson(asItIs: false)?.TurnAll(row.Pose.Joints, row.Pose.Height);
            Update();
        }

        private void OnGroupSelected(object? sender, SelectionChangedEventArgs e) => Update();

        private void OnJointSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_filling == false)
            {
                Update();
            }
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            if (Hold is { } hold && Joint is { } joint)
            {
                Turn(hold, joint, new JointTurn(0f, 0f, 0f));
            }
        }

        private void OnAnimationClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            if (OwnedWindows.OfType<AnimationMakerWindow>().FirstOrDefault() is { } existing)
            {
                existing.Activate();
                return;
            }

            new AnimationMakerWindow(_owner, () => Person?.Id == _owner.SelfId ? (PoseList.SelectedItem as PoseRow)?.Name : null).Show(this);
        }

        private async void OnKeepClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || Hold is not { } hold)
            {
                return;
            }

            var suggested = PoseList.SelectedItem is PoseRow { IsOwn: true } row ? row.Name : "My pose";
            if (await new TextPromptWindow("Keep this pose", "Name", suggested).ShowDialog<string?>(this) is not { } name || string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            _store.Keep(name.Trim(), hold.Turns, hold.Height);
            await SaveAsync();
            FillPoses();
            _filling = true;
            PoseList.SelectedItem = PoseList.Items.OfType<PoseRow>().FirstOrDefault(entry => entry.IsOwn && entry.Name == name.Trim());
            _filling = false;
            Update();
            if (hold.IsFrozen)
            {
                StatusText.Text = "Only the joints you turned are kept, not how the avatar was standing.";
            }
        }

        private async void OnDeleteClick(object? sender, RoutedEventArgs e)
        {
            if (PoseList.SelectedItem is not PoseRow { IsOwn: true } row
                || await new ConfirmWindow("Delete pose", $"Delete the pose {row.Name}?", "Delete", "Cancel").ShowDialog<bool?>(this) != true)
            {
                return;
            }

            _store.Poses.Remove(row.Pose);
            await SaveAsync();
            FillPoses();
            Update();
        }

        private async Task SaveAsync()
        {
            try
            {
                await _owner!.SavePosesAsync();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = $"The poses could not be saved: {exception.Message}";
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
