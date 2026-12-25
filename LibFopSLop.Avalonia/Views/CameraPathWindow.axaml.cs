using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>A view on the path in the list.</summary>
    public sealed record CameraPathRow(string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>Makes, plays and keeps camera paths (<see cref="CameraPath"/>).</summary>
    public partial class CameraPathWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly List<CameraPathPoint> _points = [];
        private bool _filling;
        private bool _films;
        private string? _problem;

        public CameraPathWindow()
        {
            InitializeComponent();
        }

        public CameraPathWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            owner.CameraPathChanged += OnPathChanged;
            Closed += (_, _) =>
            {
                owner.CameraPathChanged -= OnPathChanged;
                owner.StopCameraPath();
            };
            SavedBox.ItemsSource = owner.CameraPaths.ToArray();
            Fill(-1);
        }

        private int Chosen => PointList.SelectedIndex;

        private void OnPathChanged(object? sender, EventArgs e)
        {
            if (_owner?.IsOnCameraPath == false)
            {
                if (IsVisible == false)
                {
                    Show();
                }

                if (_films)
                {
                    _films = false;
                    _ = (Owner as MainWindow)?.StopFilmAsync();
                }
            }

            Update();
        }

        /// <summary>Lists the views again and chooses one.</summary>
        private void Fill(int chosen)
        {
            _filling = true;
            PointList.ItemsSource = _points.Select(Describe).ToArray();
            PointList.SelectedIndex = Math.Min(chosen, _points.Count - 1);
            _filling = false;
            Update();
        }

        private CameraPathRow Describe(CameraPathPoint point, int index)
        {
            var time = index > 0 || LoopBox.IsChecked == true ? $", after {point.Seconds:0.#} s" : string.Empty;
            if (_owner is null || _owner.RlvHidesLocation)
            {
                return new CameraPathRow($"View {index + 1}{time}");
            }

            var place = _owner.InPresentRegion(point);
            return new CameraPathRow($"View {index + 1} at {place.X:0}, {place.Y:0}, {place.Z:0}{time}");
        }

        private void Update()
        {
            var playing = _owner?.IsOnCameraPath == true;
            var chosen = Chosen;
            PlayButton.Content = playing ? "Stop" : "Play";
            PlayButton.IsEnabled = playing || _points.Count > 1;
            AddButton.IsEnabled = _points.Count < SavedCameraPath.MostPoints;
            ReplaceButton.IsEnabled = chosen >= 0;
            LookButton.IsEnabled = chosen >= 0;
            RemoveButton.IsEnabled = chosen >= 0;
            UpButton.IsEnabled = chosen > 0;
            DownButton.IsEnabled = chosen >= 0 && chosen < _points.Count - 1;
            KeepButton.IsEnabled = _points.Count > 0;
            // The text says where on the grid it is
            CopyButton.IsEnabled = _points.Count > 0 && _owner?.RlvHidesLocation == false;
            DeleteButton.IsEnabled = SavedBox.SelectedItem is SavedCameraPath;
            var hasTime = chosen > 0 || (chosen == 0 && LoopBox.IsChecked == true);
            SecondsLabel.IsEnabled = hasTime;
            SecondsBox.IsEnabled = hasTime;
            _filling = true;
            SecondsBox.Value = chosen >= 0 ? (decimal)_points[chosen].Seconds : null;
            _filling = false;
            StatusText.Text = _problem
                ?? (playing ? "Stop gives the camera back to you."
                    : _points.Count < 2 ? "Add at least two views."
                    : $"Takes {new CameraPath(_points, LoopBox.IsChecked == true).Duration:0.#} s.");
            _problem = null;
        }

        private void Start(IReadOnlyList<CameraPathPoint> points, bool isLoop)
        {
            _problem = _owner?.StartCameraPath(points, isLoop);
            Update();
        }

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            var after = Chosen >= 0 ? Chosen : _points.Count - 1;
            if (_owner?.MeasureCameraPathPoint(after >= 0 ? _points[after] : null) is not { } point)
            {
                return;
            }

            _points.Insert(after + 1, point);
            Fill(after + 1);
        }

        private void OnReplaceClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is >= 0 and var chosen && _owner?.MeasureCameraPathPoint(null) is { } point)
            {
                _points[chosen] = point with { Seconds = _points[chosen].Seconds };
                Fill(chosen);
            }
        }

        private void OnLookClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is >= 0 and var chosen)
            {
                Start([_points[chosen]], isLoop: false);
            }
        }

        private void OnUpClick(object? sender, RoutedEventArgs e) => Move(-1);

        private void OnDownClick(object? sender, RoutedEventArgs e) => Move(1);

        private void Move(int by)
        {
            var chosen = Chosen;
            if (chosen < 0 || chosen + by < 0 || chosen + by >= _points.Count)
            {
                return;
            }

            (_points[chosen], _points[chosen + by]) = (_points[chosen + by], _points[chosen]);
            Fill(chosen + by);
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is >= 0 and var chosen)
            {
                _points.RemoveAt(chosen);
                Fill(chosen);
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is not { } clipboard || _points.Count == 0 || _owner is null or { RlvHidesLocation: true })
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(CameraPathText.Write(_points));
                _problem = _points.Count == 1 ? "Copied the view." : $"Copied {_points.Count} views.";
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                _problem = "The clipboard is busy. Try again.";
            }

            Update();
        }

        private async void OnPasteClick(object? sender, RoutedEventArgs e)
        {
            string? text = null;
            try
            {
                text = Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
            }

            var read = CameraPathText.Read(text).Take(SavedCameraPath.MostPoints - _points.Count).ToArray();
            if (read.Length == 0)
            {
                _problem = "There are no camera views in the clipboard.";
                Update();
                return;
            }

            var after = Chosen >= 0 ? Chosen : _points.Count - 1;
            _points.InsertRange(after + 1, read);
            _problem = read.Length == 1 ? "Added a view." : $"Added {read.Length} views.";
            DiagnosticsHub.Record("camera-path", "Views pasted.", new { read.Length });
            Fill(after + read.Length);
        }

        private void OnPointSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_filling == false)
            {
                Update();
            }
        }

        private void OnSecondsChanged(object? sender, NumericUpDownValueChangedEventArgs e)
        {
            if (_filling || Chosen is not (>= 0 and var chosen) || e.NewValue is not { } seconds)
            {
                return;
            }

            _points[chosen] = _points[chosen] with
            {
                Seconds = Math.Clamp((double)seconds, CameraPathPoint.ShortestSeconds, CameraPathPoint.LongestSeconds),
            };
            Fill(chosen);
        }

        private void OnLoopChanged(object? sender, RoutedEventArgs e)
        {
            if (_filling == false)
            {
                Fill(Chosen);
            }
        }

        private void OnPlayClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.IsOnCameraPath == true)
            {
                _owner.StopCameraPath();
                return;
            }

            Start(_points, LoopBox.IsChecked == true);
            if (_owner?.IsOnCameraPath == true && FilmBox.IsChecked == true && Owner is MainWindow main)
            {
                _problem = main.StartFilm();
                _films = _problem is null;
                Update();
            }

            if (_owner?.IsOnCameraPath == true && HideBox.IsChecked == true)
            {
                Hide();
            }
        }

        private void OnSavedSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_filling || SavedBox.SelectedItem is not SavedCameraPath path)
            {
                return;
            }

            _points.Clear();
            _points.AddRange(path.Points);
            _filling = true;
            LoopBox.IsChecked = path.IsLoop;
            _filling = false;
            if (path.Region.Length > 0 && path.Region != _owner?.RegionName)
            {
                _problem = $"Made in {path.Region}.";
            }

            Fill(-1);
        }

        private async void OnKeepClick(object? sender, RoutedEventArgs e)
        {
            var suggested = (SavedBox.SelectedItem as SavedCameraPath)?.Name ?? "My path";
            if (_owner is null || await new TextPromptWindow("Keep this path", "Name", suggested).ShowDialog<string?>(this) is not { } name || string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            var kept = _owner.SaveCameraPath(name, _points, LoopBox.IsChecked == true);
            _filling = true;
            SavedBox.ItemsSource = _owner.CameraPaths.ToArray();
            SavedBox.SelectedItem = kept;
            _filling = false;
            Update();
        }

        private async void OnDeleteClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || SavedBox.SelectedItem is not SavedCameraPath path
                || await new ConfirmWindow("Delete path", $"Delete the path {path.Name}?", "Delete", "Cancel").ShowDialog<bool?>(this) != true)
            {
                return;
            }

            _owner.DeleteCameraPath(path);
            _filling = true;
            SavedBox.ItemsSource = _owner.CameraPaths.ToArray();
            SavedBox.SelectedItem = null;
            _filling = false;
            Update();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
