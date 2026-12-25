using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>What a file with saved objects holds, and building it.</summary>
    public partial class BlueprintWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObjectBlueprint _blueprint = new();
        private CancellationTokenSource? _building;

        public BlueprintWindow()
        {
            InitializeComponent();
        }

        public BlueprintWindow(MainViewModel owner, string fileName, ObjectBlueprint blueprint)
            : this()
        {
            _owner = owner;
            _blueprint = blueprint;
            var size = blueprint.Bounds().Size;
            FileText.Text = fileName;
            SummaryText.Text = $"{blueprint.PartCount} part{(blueprint.PartCount == 1 ? string.Empty : "s")}, {size.X:0.##} × {size.Y:0.##} × {size.Z:0.##} m. "
                + "The new objects are yours and count towards what the land can hold. Scripts and contents are not in the file.";
            ObjectList.ItemsSource = blueprint.Objects.Select(static item => $"{item.Parts[0].Name} ({item.Parts.Count})").ToArray();
            Closing += (_, _) => _building?.Cancel();
        }

        private async void OnBuildClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner || _building is not null)
            {
                return;
            }

            if (owner.PlaceInFront(_blueprint.Bounds().Size) is not { } place)
            {
                StatusText.Text = "Sign in first.";
                return;
            }

            using var building = new CancellationTokenSource();
            _building = building;
            BuildButton.IsEnabled = false;
            CloseButton.Content = "Cancel";
            Progress.Maximum = _blueprint.PartCount;
            Progress.Value = 0;
            Progress.IsVisible = true;
            StatusText.Text = "Building…";
            try
            {
                var roots = await owner.BuildObjectsAsync(_blueprint, place, new Progress<BlueprintProgress>(ShowProgress), building.Token);
                StatusText.Text = roots.Count == 1 ? "Built. It stands in front of you." : $"Built {roots.Count} objects. They stand in front of you.";
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Cancelled. What was built is in the Trash.";
            }
            catch (Exception exception)
            {
                StatusText.Text = ErrorText.Describe(exception);
            }
            finally
            {
                _building = null;
                Progress.IsVisible = false;
                CloseButton.Content = "Close";
                BuildButton.IsEnabled = true;
            }
        }

        private void ShowProgress(BlueprintProgress progress)
        {
            Progress.Value = progress.Done;
            if (_building is { IsCancellationRequested: false })
            {
                StatusText.Text = $"Building… {progress.Done} of {progress.Total} parts";
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            if (_building is { } building)
            {
                StatusText.Text = "Stopping and clearing away…";
                building.Cancel();
                return;
            }

            Close();
        }
    }
}
