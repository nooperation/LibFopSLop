using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record OverrideStateRow(OverrideState State, int Count)
    {
        public string Text => Count == 0 ? OverrideStates.Label(State) : $"{OverrideStates.Label(State)} ({Count})";

        public override string ToString() => Text;
    }

    public sealed record OverrideStepRow(OverrideStep Step, bool IsPlaying)
    {
        public string Text => IsPlaying ? $"{Step.Name} (playing)" : Step.Name;

        public FontWeight Weight => IsPlaying ? FontWeight.SemiBold : FontWeight.Normal;

        public override string ToString() => Text;
    }

    /// <summary>Edits the animation sets and shows what the overrider plays.</summary>
    public partial class AnimationOverriderWindow : Window
    {
        private readonly MainViewModel? _owner;
        private bool _isRefreshing;

        public AnimationOverriderWindow()
        {
            InitializeComponent();
        }

        public AnimationOverriderWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            owner.AnimationOverridesChanged += OnOverridesChanged;
            Closed += (_, _) => owner.AnimationOverridesChanged -= OnOverridesChanged;
            Refresh();
            StateList.SelectedIndex = 0;
        }

        private AnimationOverrideStore Store => _owner?.AnimationOverrides ?? new AnimationOverrideStore();

        private OverrideState SelectedState => (StateList.SelectedItem as OverrideStateRow)?.State ?? OverrideState.Standing;

        private void OnOverridesChanged(object? sender, EventArgs e) => Refresh();

        private void Refresh()
        {
            _isRefreshing = true;
            try
            {
                var store = Store;
                var set = store.Current();
                EnabledBox.IsChecked = store.Enabled;
                var names = store.Sets.Select(static entry => entry.Name).ToArray();
                if (SetBox.ItemsSource is not string[] shown || shown.SequenceEqual(names) == false)
                {
                    SetBox.ItemsSource = names;
                }

                SetBox.SelectedItem = set?.Name;
                SetBox.IsEnabled = names.Length > 0;
                RenameButton.IsEnabled = set is not null;
                DeleteButton.IsEnabled = set is not null;
                OptionPanel.IsEnabled = set is not null;
                SetPanel.IsEnabled = set is not null;
                SitsBox.IsChecked = set?.ReplaceSits == true;
                YieldBox.IsChecked = set?.YieldToSeat == true;
                YieldBox.IsEnabled = set?.ReplaceSits == true;
                MouselookBox.IsChecked = set?.NoStandsInMouselook == true;
                RefreshStates(set);
                RefreshSteps(set);
                RefreshPlaying(store, set);
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        private void RefreshStates(AnimationOverrideSet? set)
        {
            var rows = OverrideStates.All
                .Select(state => new OverrideStateRow(state, set?.States.GetValueOrDefault(state)?.Steps.Count ?? 0))
                .ToArray();
            if (StateList.ItemsSource is OverrideStateRow[] shown && shown.SequenceEqual(rows))
            {
                return;
            }

            var index = Math.Max(0, StateList.SelectedIndex);
            StateList.ItemsSource = rows;
            StateList.SelectedIndex = index;
        }

        private void RefreshSteps(AnimationOverrideSet? set)
        {
            var state = SelectedState;
            var animations = set?.States.GetValueOrDefault(state);
            var playing = _owner?.AnimationOverridePosition(state) ?? -1;
            var rows = (animations?.Steps ?? []).Select((step, index) => new OverrideStepRow(step, index == playing)).ToArray();
            if (StepList.ItemsSource is not OverrideStepRow[] shown || shown.SequenceEqual(rows) == false)
            {
                var index = StepList.SelectedIndex;
                StepList.ItemsSource = rows;
                StepList.SelectedIndex = Math.Min(index, rows.Length - 1);
            }

            CycleBox.Value = (decimal)(animations?.CycleSeconds ?? 0);
            RandomBox.IsChecked = animations?.Random == true;
            UpdateButtons();
        }

        private void RefreshPlaying(AnimationOverrideStore store, AnimationOverrideSet? set)
        {
            var active = set is null || _owner is null
                ? []
                : OverrideStates.All
                    .Where(state => _owner.AnimationOverridePosition(state) >= 0 && set.Has(state))
                    .Select(state => $"{OverrideStates.Label(state)}: {set.For(state).Steps[Math.Min(_owner.AnimationOverridePosition(state), set.For(state).Steps.Count - 1)].Name}")
                    .ToArray();
            PlayingText.Text = active.Length > 0
                ? "Playing " + string.Join("; ", active)
                : store.Enabled == false ? "Off."
                : set is null ? "There is no set yet."
                : _owner?.AnimationOverrideState is { } state ? $"{OverrideStates.Label(state)}: the built-in animation plays."
                : "Something you wear plays its own animation for this, so yours does not play. Take that off, or press Alt+Shift+A to stop it.";
            PreviousButton.IsEnabled = active.Length > 0;
            NextButton.IsEnabled = active.Length > 0;
        }

        private void UpdateButtons()
        {
            var index = StepList.SelectedIndex;
            RemoveButton.IsEnabled = index >= 0;
            PickButton.IsEnabled = index >= 0;
            UpButton.IsEnabled = index > 0;
            DownButton.IsEnabled = index >= 0 && index < StepList.ItemCount - 1;
        }

        private void Change(Action<AnimationOverrideSet> change)
        {
            if (_isRefreshing || _owner is null || Store.Current() is not { } set)
            {
                return;
            }

            change(set);
            _owner.ApplyAnimationOverrideChange();
        }

        private void OnEnabledChanged(object? sender, RoutedEventArgs e)
        {
            if (_isRefreshing || _owner is null)
            {
                return;
            }

            Store.Enabled = EnabledBox.IsChecked == true;
            StatusText.Text = Store.Enabled && Store.Sets.Count == 0 ? "Make or import a set first." : string.Empty;
            _owner.ApplyAnimationOverrideChange();
        }

        private void OnPreviousClick(object? sender, RoutedEventArgs e) => _owner?.MoveAnimationOverride(-1);

        private void OnNextClick(object? sender, RoutedEventArgs e) => _owner?.MoveAnimationOverride(1);

        private void OnSetSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (SetBox.SelectedItem is string name)
            {
                Change(_ => Store.Selected = name);
            }
        }

        private async void OnNewSetClick(object? sender, RoutedEventArgs e)
        {
            if (await new TextPromptWindow("New animation set", "Name", "My animations").ShowDialog<string?>(this) is { } name && _owner is not null)
            {
                Store.Add(new AnimationOverrideSet { Name = name });
                _owner.ApplyAnimationOverrideChange();
            }
        }

        private async void OnRenameSetClick(object? sender, RoutedEventArgs e)
        {
            if (Store.Current() is not { } set
                || await new TextPromptWindow("Rename animation set", "Name", set.Name).ShowDialog<string?>(this) is not { } name)
            {
                return;
            }

            if (Store.Find(name) is { } other && ReferenceEquals(other, set) == false)
            {
                StatusText.Text = $"There is a set called {other.Name} already.";
                return;
            }

            Change(_ =>
            {
                set.Name = name;
                Store.Selected = name;
            });
        }

        private async void OnDeleteSetClick(object? sender, RoutedEventArgs e)
        {
            if (Store.Current() is not { } set)
            {
                return;
            }

            var confirm = new ConfirmWindow(
                "Delete animation set", $"Delete the set {set.Name}? The animations stay in your inventory.", "Delete", "Cancel");
            if (await confirm.ShowDialog<bool>(this))
            {
                Change(_ =>
                {
                    Store.Sets.Remove(set);
                    Store.Selected = Store.Sets.FirstOrDefault()?.Name ?? string.Empty;
                });
            }
        }

        private void OnImportClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var menu = new MenuFlyout();
            var fromNotecard = new MenuItem { Header = "From a notecard…" };
            fromNotecard.Click += (_, _) => PickNotecard();
            menu.Items.Add(fromNotecard);
            foreach (var folder in _owner.AnimationOverrideFolders())
            {
                var fromFolder = new MenuItem { Header = new TextBlock { Text = $"From the folder {folder.Name.Split(':')[0]}" } };
                fromFolder.Click += (_, _) => _ = ImportAsync(folder.Name.Split(':')[0], () => _owner.ImportAnimationFolderAsync(folder));
                menu.Items.Add(fromFolder);
            }

            menu.ShowAt(ImportButton);
        }

        private void PickNotecard()
        {
            if (_owner is { } owner)
            {
                new InventoryItemPickerWindow(
                    owner,
                    InventoryPickKind.Notecard,
                    items => _ = ImportAsync(items[0].Name, () => owner.ImportAnimationNotecardAsync(items[0])),
                    "one that lists animations by state, next to the animations",
                    allowsSeveral: false).Show(this);
            }
        }

        private async Task ImportAsync(string name, Func<Task<IReadOnlyList<string>>> import)
        {
            ImportButton.IsEnabled = false;
            StatusText.Text = $"Reading {name}…";
            try
            {
                var problems = await import();
                StatusText.Text = problems.Count switch
                {
                    0 => $"Read {name}.",
                    <= 3 => $"Read {name}. {string.Join(' ', problems)}",
                    _ => $"Read {name}. {string.Join(' ', problems.Take(3))} And {problems.Count - 3} more like these.",
                };
            }
            catch (Exception exception)
            {
                StatusText.Text = $"{name} could not be read: {ErrorText.Describe(exception)}";
            }
            finally
            {
                ImportButton.IsEnabled = true;
            }
        }

        private void OnOptionChanged(object? sender, RoutedEventArgs e)
        {
            Change(set =>
            {
                set.ReplaceSits = SitsBox.IsChecked == true;
                set.YieldToSeat = YieldBox.IsChecked == true;
                set.NoStandsInMouselook = MouselookBox.IsChecked == true;
            });
        }

        private void OnStateSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_isRefreshing == false)
            {
                Refresh();
            }
        }

        private void OnStepSelected(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

        private void OnStepDoubleTapped(object? sender, TappedEventArgs e) => OnPickClick(sender, e);

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                var state = SelectedState;
                new InventoryItemPickerWindow(
                    _owner, InventoryPickKind.Animation, items => AddAnimations(state, items), OverrideStates.Label(state), allowsSeveral: true).Show(this);
            }
        }

        private void AddAnimations(OverrideState state, IReadOnlyList<InventoryItem> items)
        {
            Change(set => set.For(state).Steps.AddRange(
                items.Select(static item => new OverrideStep(new OverrideAnimation(item.Name, item.AssetId!.Value, item.Id)))));
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            var index = StepList.SelectedIndex;
            if (index >= 0)
            {
                Change(set => set.For(SelectedState).Steps.RemoveAt(index));
            }
        }

        private void OnUpClick(object? sender, RoutedEventArgs e) => MoveStep(-1);

        private void OnDownClick(object? sender, RoutedEventArgs e) => MoveStep(1);

        private void MoveStep(int by)
        {
            var from = StepList.SelectedIndex;
            var to = from + by;
            if (from < 0 || to < 0 || to >= StepList.ItemCount)
            {
                return;
            }

            Change(set =>
            {
                var steps = set.For(SelectedState).Steps;
                (steps[from], steps[to]) = (steps[to], steps[from]);
            });
            StepList.SelectedIndex = to;
        }

        private void OnPickClick(object? sender, RoutedEventArgs e)
        {
            if (StepList.SelectedIndex >= 0)
            {
                _owner?.PickAnimationOverride(SelectedState, StepList.SelectedIndex);
            }
        }

        private void OnCycleChanged(object? sender, NumericUpDownValueChangedEventArgs e)
        {
            Change(set => set.For(SelectedState).CycleSeconds = (double)(CycleBox.Value ?? 0));
        }

        private void OnRandomChanged(object? sender, RoutedEventArgs e)
        {
            Change(set => set.For(SelectedState).Random = RandomBox.IsChecked == true);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
