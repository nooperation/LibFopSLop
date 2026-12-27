using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>What happens to music that plays: going on after the station breaks off, and the music keys of the keyboard.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan s_steadyMusic = TimeSpan.FromMinutes(1);

    private MediaKeys? _mediaKeys;
    private DispatcherTimer? _musicRetry;
    private int _musicRetries;
    private long _musicStartedAt;
    private (string Url, string? Station)? _lastMusic;
    private string? _triedMusicUrl;

    /// <summary>How long to wait before the given attempt, counted from 0; null when it is time to give up.</summary>
    internal static TimeSpan? MusicRetryDelay(int attempt)
    {
        return attempt switch
        {
            0 => TimeSpan.FromSeconds(2),
            1 => TimeSpan.FromSeconds(5),
            2 => TimeSpan.FromSeconds(15),
            3 => TimeSpan.FromSeconds(30),
            4 => TimeSpan.FromSeconds(60),
            _ => null,
        };
    }

    private void NoteMusicStarted(string url, string? station)
    {
        _lastMusic = (url, station);
        _musicStartedAt = Environment.TickCount64;
    }

    private void ForgetMusicRetries()
    {
        _musicRetry?.Stop();
        _musicRetries = 0;
    }

    // Only when the music ends by itself: Stop does not raise it.
    private void OnMusicEnded(object? sender, EventArgs e)
    {
        if (_musicState != "playing")
        {
            return;
        }

        if (_musicIsFile)
        {
            SetMusicState("ended");
            return;
        }

        if (Environment.TickCount64 - _musicStartedAt > s_steadyMusic.TotalMilliseconds)
        {
            _musicRetries = 0;
        }

        RetryMusicLater();
    }

    private void RetryMusicLater()
    {
        if (MusicRetryDelay(_musicRetries) is not { } delay)
        {
            SetMusicState("ended");
            _viewModel?.Announcer.Announce("The music broke off and the station does not answer.", AnnouncementPriority.Polite);
            return;
        }

        _musicRetries++;
        SetMusicState("reconnecting");
        DiagnosticsHub.Record("parcel-music", "The music broke off.", new { attempt = _musicRetries, seconds = delay.TotalSeconds });
        if (_musicRetry is null)
        {
            _musicRetry = new DispatcherTimer();
            _musicRetry.Tick += (_, _) =>
            {
                _musicRetry.Stop();
                RunInBackground(RetryMusicAsync);
            };
        }

        _musicRetry.Interval = delay;
        _musicRetry.Start();
    }

    /// <summary>A stream cannot change its device, so it starts again on the one the user picked now.</summary>
    private void MoveMusic()
    {
        if (_musicState == "playing" && _lastMusic is not null)
        {
            _musicRetries = 0;
            RetryMusicLater();
        }
    }

    private async Task RetryMusicAsync()
    {
        if (_musicState == "reconnecting" && _lastMusic is { } last
            && await PlayMusicAsync(last.Url, last.Station, again: true) == "failed")
        {
            RetryMusicLater();
        }
    }

    /// <summary>The keys belong to the viewer only while its music plays or was paused with them.</summary>
    internal void UpdateMediaKeys()
    {
        var wanted = _viewModel?.UsesMediaKeys == true && _musicState is "connecting" or "playing" or "reconnecting" or "paused";
        if (wanted || _mediaKeys is not null)
        {
            _mediaKeys ??= new MediaKeys(this, OnMediaKey);
            _mediaKeys.Hold(wanted);
        }
    }

    internal void OnMediaKey(MediaKey key)
    {
        DiagnosticsHub.Record("parcel-music", "Media key.", new { key = key.ToString(), state = _musicState });
        switch (key)
        {
            case MediaKey.PlayPause when _musicState == "paused" && _lastMusic is { } last:
                RunInBackground(() => PlayMusicAsync(last.Url, last.Station, agreed: true));
                break;
            case MediaKey.PlayPause:
                // A stream that has not started yet has nothing to go on with
                var played = _musicState is "playing" or "reconnecting";
                StopParcelMusic();
                if (played)
                {
                    SetMusicState("paused");
                }

                _viewModel?.Announcer.Announce(played ? "Music paused." : "Music stopped.", AnnouncementPriority.Polite);
                break;
            case MediaKey.Stop:
                StopParcelMusic();
                _viewModel?.Announcer.Announce("Music stopped.", AnnouncementPriority.Polite);
                break;
            default:
                PlayStationBeside(key == MediaKey.Next ? 1 : -1);
                break;
        }
    }

    private void PlayStationBeside(int step)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (MusicStation.Beside(viewModel.MusicStations, _triedMusicUrl, step) is { } station)
        {
            RunInBackground(async () =>
            {
                // The keys stay with the viewer, to try the next one
                if (await PlayStationAsync(station) is "failed" or "blocked" && _lastMusic is not null)
                {
                    SetMusicState("paused");
                }
            });
            return;
        }

        viewModel.Announcer.Announce("There is no other station in My stations.", AnnouncementPriority.Polite);
    }
}
