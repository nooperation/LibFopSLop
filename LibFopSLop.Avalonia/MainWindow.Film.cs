using System.Globalization;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>Films the world view (<see cref="FilmRecorder"/>).</summary>
public partial class MainWindow
{
    internal (bool Runs, float Milliseconds) ColorVisionCost => WorldViewport.ColorVisionCost;

    private FilmRecorder? _film;
    private FilmResult? _lastFilm;
    private DispatcherTimer? _filmClock;

    /// <summary>Raised when a film starts, goes on for another half second, or ends.</summary>
    internal event EventHandler? FilmChanged;

    internal FilmRecorder? Film => _film;

    internal FilmResult? LastFilm => _lastFilm;

    internal string FilmFolder => _viewModel?.Settings.FilmFolder is { Length: > 0 } chosen
        ? chosen
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "LibFopSLop");

    /// <summary>Starts to film as set up in the film window; returns why not when it cannot.</summary>
    internal string? StartFilm()
    {
        if (_viewModel is not { } viewModel || _film is not null)
        {
            return _film is null ? "Sign in first." : "A film is running already.";
        }

        if (viewModel.WorldHudOnly)
        {
            return "The HUD-only view has no world to film.";
        }

        CenterTabs.SelectedItem = WorldTab; // Only a view that is showing renders
        UpdateLayout();
        if (WorldViewport.CanFilm == false)
        {
            return "The world view is not ready, or this graphics driver cannot read pictures back.";
        }

        var settings = viewModel.Settings;
        var scaling = RenderScaling;
        var (width, height) = FilmOptions.Fit(
            (int)Math.Round(WorldViewport.Bounds.Width * scaling),
            (int)Math.Round(WorldViewport.Bounds.Height * scaling),
            settings.FilmHeight);
        var name = TrueTime.Now.LocalDateTime.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".mp4";
        var lapse = TimeSpan.FromSeconds(settings.FilmLapse);
        // The sounds of an hour do not fit a time-lapse film of a minute
        var withSound = settings.FilmSound && lapse == TimeSpan.Zero;
        var options = new FilmOptions(width, height, settings.FilmRate, withSound, settings.FilmInterface) { Lapse = lapse };
        var film = new FilmRecorder(Path.Combine(FilmFolder, name), options);
        _film = film;
        _lastFilm = null;
        WorldViewport.Film = film;
        if (withSound)
        {
            viewModel.Audio.Mixer.Listener = film.AddSound;
        }

        // It can end by itself: no encoder, a full disk
        _ = film.Finished.ContinueWith(ended => Dispatcher.UIThread.Post(() => FilmEnded(film, ended.Result)), TaskScheduler.Default);
        _filmClock ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => ShowFilmTime());
        _filmClock.Start();
        ShowFilmTime();
        viewModel.Announcer.Announce("Filming.", AnnouncementPriority.Polite);
        DiagnosticsHub.Record("film", "Film started.", new { width, height, rate = settings.FilmRate, sound = withSound, lapse = settings.FilmLapse, withInterface = settings.FilmInterface });
        return null;
    }

    /// <summary>Ends the film, if there is one, and waits for its file.</summary>
    internal async Task<FilmResult?> StopFilmAsync()
    {
        if (_film is not { } film)
        {
            return _lastFilm;
        }

        var result = await film.StopAsync();
        FilmEnded(film, result);
        return result;
    }

    internal object DescribeFilm(string? problem)
    {
        return new
        {
            problem,
            isFilming = _film is not null,
            seconds = _film?.Elapsed.TotalSeconds,
            frames = _film?.Frames,
            dropped = _film?.Dropped,
            size = _film is { } film ? $"{film.Options.Width} x {film.Options.Height}" : null,
            costMilliseconds = WorldViewport.FilmCost.Last,
            slowestMilliseconds = WorldViewport.FilmCost.Slowest,
            last = _lastFilm,
        };
    }

    private void FilmEnded(FilmRecorder film, FilmResult result)
    {
        if (ReferenceEquals(_film, film) == false)
        {
            return;
        }

        _film = null;
        _lastFilm = result;
        WorldViewport.Film = null;
        _filmClock?.Stop();
        ShowFilmTime();
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        viewModel.Audio.Mixer.Listener = null;
        var said = result.Problem ?? $"The film is saved: {Path.GetFileName(result.Path)}, {result.Length}.";
        viewModel.Announcer.Announce(said, result.Problem is null ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
        DiagnosticsHub.Record("film", "Film ended.", result);
    }

    private void ShowFilmTime()
    {
        FilmBadge.IsVisible = _film is not null;
        if (_film is { } film)
        {
            FilmBadge.Content = $"● {film.Elapsed:m\\:ss}";
        }

        FilmChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnFilmBadgeClick(object? sender, RoutedEventArgs e) => RunInBackground(StopFilmAsync);

    private void OnFilmMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<FilmWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new FilmWindow(this, _viewModel.Settings).Show(this);
    }
}
