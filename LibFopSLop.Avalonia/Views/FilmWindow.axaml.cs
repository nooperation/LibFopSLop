using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Sets up a film of the world view, and starts and ends it.</summary>
    public partial class FilmWindow : Window
    {
        private static readonly int[] s_heights = [0, 1080, 720, 480];
        private static readonly int[] s_rates = [30, 60];
        private static readonly int[] s_lapses = [0, 1, 2, 5, 10, 30, 60];

        private readonly MainWindow? _main;
        private readonly ViewerSettings _settings = new();
        private string? _problem;

        public FilmWindow()
        {
            InitializeComponent();
            SizeBox.ItemsSource = new[] { "As large as the world view", "At most 1080 lines", "At most 720 lines", "At most 480 lines" };
            RateBox.ItemsSource = new[] { "30", "60" };
            LapseBox.ItemsSource = s_lapses.Select(static seconds => seconds switch
            {
                0 => "Real speed",
                1 => "Time-lapse: a picture every second",
                60 => "Time-lapse: a picture every minute",
                _ => $"Time-lapse: a picture every {seconds} seconds",
            }).ToArray();
        }

        public FilmWindow(MainWindow main, ViewerSettings settings)
            : this()
        {
            _main = main;
            _settings = settings;
            SizeBox.SelectedIndex = Math.Max(0, Array.IndexOf(s_heights, settings.FilmHeight));
            RateBox.SelectedIndex = Math.Max(0, Array.IndexOf(s_rates, settings.FilmRate));
            LapseBox.SelectedIndex = Math.Max(0, Array.IndexOf(s_lapses, settings.FilmLapse));
            SoundBox.IsChecked = settings.FilmSound;
            InterfaceBox.IsChecked = settings.FilmInterface;
            main.FilmChanged += OnFilmChanged;
            Closed += (_, _) =>
            {
                main.FilmChanged -= OnFilmChanged;
                Keep();
            };
            Update();
        }

        private void OnFilmChanged(object? sender, EventArgs e) => Update();

        private void OnLapseChanged(object? sender, SelectionChangedEventArgs e) => SoundBox.IsEnabled = LapseBox.SelectedIndex <= 0;

        private void Keep()
        {
            _settings.FilmHeight = s_heights[Math.Max(0, SizeBox.SelectedIndex)];
            _settings.FilmRate = s_rates[Math.Max(0, RateBox.SelectedIndex)];
            _settings.FilmLapse = s_lapses[Math.Max(0, LapseBox.SelectedIndex)];
            _settings.FilmSound = SoundBox.IsChecked == true;
            _settings.FilmInterface = InterfaceBox.IsChecked == true;
            _settings.Save();
        }

        private void Update()
        {
            if (_main is null)
            {
                return;
            }

            var film = _main.Film;
            SetUpPanel.IsEnabled = film is null;
            FilmButton.Content = film is null ? "Start" : "Stop";
            FilmButton.IsEnabled = film?.IsStopping != true;
            FolderText.Text = _main.FilmFolder;
            ToolTip.SetTip(FolderText, _main.FilmFolder);
            if (film is not null)
            {
                var left = film.Dropped > 0 ? $", {film.Dropped} pictures left out because this computer is too slow for them" : string.Empty;
                var lapse = film.Options.IsLapse ? $", {film.Frames} pictures so far, which play for {film.Frames / (double)film.Options.FramesPerSecond:0.0} seconds" : string.Empty;
                StatusText.Text = $"Filming, {film.Options.Width} × {film.Options.Height}{lapse}{left}.";
            }
            else
            {
                StatusText.Text = _problem ?? (_main.LastFilm is { } last
                    ? last.Problem ?? $"Saved as {Path.GetFileName(last.Path)}, {last.Length}."
                    : string.Empty);
            }

            StatusText.IsVisible = StatusText.Text.Length > 0;
        }

        private async void OnFilmClick(object? sender, RoutedEventArgs e)
        {
            if (_main is null)
            {
                return;
            }

            if (_main.Film is not null)
            {
                FilmButton.IsEnabled = false;
                await _main.StopFilmAsync();
                return;
            }

            Keep();
            _problem = _main.StartFilm();
            Update();
        }

        private async void OnFolderClick(object? sender, RoutedEventArgs e)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for films" });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            {
                _settings.FilmFolder = path;
                Keep();
                Update();
            }
        }

        private async void OnShowClick(object? sender, RoutedEventArgs e)
        {
            if (_main is null)
            {
                return;
            }

            try
            {
                await Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(_main.FilmFolder));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = exception.Message;
                StatusText.IsVisible = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
