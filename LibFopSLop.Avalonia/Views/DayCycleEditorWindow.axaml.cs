using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Day cycle editor (EV3, <c>LLFloaterEditExtDayCycle</c>).</summary>
    public partial class DayCycleEditorWindow : Window, IEnvironmentEditorHost
    {
        public DayCycleEditorWindow()
        {
            InitializeComponent();
        }

        public DayCycleEditorWindow(DayCycleEditorViewModel editor)
            : this()
        {
            Editor = editor;
            editor.PromptNameAsync = async initial =>
                await new TextPromptWindow("Save day cycle as", "Name for the new settings item", initial).ShowDialog<string?>(this);
            DataContext = editor;
            TrackList.SelectedItem = editor.Tracks.First(option => option.Index == editor.SelectedTrack);
            editor.TimelineChanged += (_, _) => Timeline.SetState(editor.Keyframes, editor.SelectedKeyframe, (float)editor.Time);
            Timeline.TimeRequested += (_, position) =>
            {
                editor.StopPlay();
                editor.SelectFrame(position);
            };
            Timeline.AddRequested += (_, position) =>
            {
                editor.StopPlay();
                editor.SelectFrame(position);
                editor.AddFrame();
            };
            Timeline.MoveRequested += (_, move) => editor.MoveKeyframe(move.From, move.To, move.Copy);
            Opened += async (_, _) => await editor.BeginAsync();
            UnsavedChanges.Guard(this, () => editor.IsDirty ? $"The changes to {editor.Name} are" : null);
            Closed += (_, _) => editor.Close();
        }

        public DayCycleEditorViewModel? Editor { get; }

        MainViewModel? IEnvironmentEditorHost.Session => Editor?.Session;

        /// <summary>Selects a panel tab by header on the visible panel set (diagnostics).</summary>
        public bool SelectTab(string header) => Editor?.IsWaterTrack == true ? WaterTabs.SelectTab(header) : SkyTabs.SelectTab(header);

        private void OnTrackSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (TrackList.SelectedItem is DayCycleTrackOption option)
            {
                Editor?.SelectTrack(option.Index);
            }
        }

        private void OnCloneSourceChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox { SelectedItem: DayCycleTrackOption option } combo)
            {
                Editor?.CloneTrackFrom(option.Index);
                combo.SelectedItem = null;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
