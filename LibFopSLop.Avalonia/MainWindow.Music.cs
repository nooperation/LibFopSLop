using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>The music keys of the keyboard, over the <see cref="MusicPlayer"/> all apps share.</summary>
public partial class MainWindow
{
    private MusicPlayer? _music;
    private MediaKeys? _mediaKeys;

    /// <summary>What plays the music of parcels and stations.</summary>
    internal MusicPlayer? Music => _music;

    private void AttachMusic(MainViewModel viewModel)
    {
        _music?.Dispose();
        _music = new MusicPlayer(viewModel, new SoundPreviewService(), request => AskAboutAddressAsync(viewModel, request));
        _music.Changed += () =>
        {
            UpdateMediaKeys();
            RefreshTaskbarButton();
        };
    }

    internal object? DescribeParcelMusic() => _music?.Describe(_mediaKeys?.Held.Select(static key => key.ToString()).ToArray() ?? []);

    /// <summary>The keys belong to the viewer only while its music plays or was paused with them.</summary>
    internal void UpdateMediaKeys()
    {
        var wanted = _viewModel?.UsesMediaKeys == true && _music?.State is MusicState.Connecting or MusicState.Playing or MusicState.Reconnecting or MusicState.Paused;
        if (wanted || _mediaKeys is not null)
        {
            _mediaKeys ??= new MediaKeys(this, OnMediaKey);
            _mediaKeys.Hold(wanted);
        }
    }

    internal void OnMediaKey(MediaKey key)
    {
        if (_music is not { } music)
        {
            return;
        }

        DiagnosticsHub.Record("parcel-music", "Media key.", new { key = key.ToString(), state = music.State.ToString() });
        switch (key)
        {
            case MediaKey.PlayPause when music.State == MusicState.Paused:
                RunInBackground(music.ResumeAsync);
                break;
            case MediaKey.PlayPause:
                _viewModel?.Announcer.Announce(music.Pause() ? "Music paused." : "Music stopped.", AnnouncementPriority.Polite);
                break;
            case MediaKey.Stop:
                music.Stop();
                _viewModel?.Announcer.Announce("Music stopped.", AnnouncementPriority.Polite);
                break;
            default:
                PlayStationBeside(music, key == MediaKey.Next ? 1 : -1);
                break;
        }
    }

    private void PlayStationBeside(MusicPlayer music, int step)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (MusicStation.Beside(viewModel.MusicStations, music.TriedUrl, step) is { } station)
        {
            RunInBackground(async () =>
            {
                // The keys stay with the viewer, to try the next one
                if (await music.PlayStationAsync(station) is MusicState.Failed or MusicState.Blocked && music.Last is not null)
                {
                    music.WaitPaused();
                }
            });
            return;
        }

        viewModel.Announcer.Announce("There is no other station in My stations.", AnnouncementPriority.Polite);
    }
}
