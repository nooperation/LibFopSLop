using System.ComponentModel;
using Android.App;
using Android.Content;
using Android.Media;
using Android.Media.Session;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>
/// The music of the place as Android expects of any app with music: controls on the lock screen and for headphones, quiet
/// while somebody calls or another app plays, and never out loud because the headphones were pulled out.
/// </summary>
internal sealed class PhoneMusic
{
    private const int NotificationId = 2;

    private readonly MainViewModel _viewModel;
    private readonly AudioManager? _audio = Application.Context.GetSystemService(Context.AudioService) as AudioManager;
    private readonly AudioFocusRequestClass _focus;
    private readonly Unplugged _unplugged;
    private MediaSession? _session;
    private bool _hasFocus;
    private bool _isInterrupted;

    /// <param name="ask">Puts a question about an address to the user.</param>
    public PhoneMusic(MainViewModel viewModel, Func<UrlPermissionRequest, Task<bool>> ask)
    {
        _viewModel = viewModel;
        Player = new MusicPlayer(viewModel, new AndroidMusicOutput(), ask);
        Player.Changed += OnChanged;
        _unplugged = new Unplugged(Pause);
        _focus = new AudioFocusRequestClass.Builder(AudioFocus.Gain)
            .SetAudioAttributes(Attributes)!
            .SetOnAudioFocusChangeListener(new FocusListener(OnFocusChanged))!
            .Build()!;
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    public static AudioAttributes Attributes { get; } = new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!;

    public MusicPlayer Player { get; }

    /// <summary>The address of the music where the user is, if there is any.</summary>
    public string? PlaceUrl => _viewModel.CurrentParcel?.MusicUrl;

    public string PlaceName => UrlPermissionRequest.Plain(_viewModel.RlvLocationText(_viewModel.CurrentParcel?.Name ?? string.Empty));

    /// <summary>What plays, for a line of text: the song, or where it comes from.</summary>
    public string Title => Player.State switch
    {
        MusicState.Connecting => "Connecting…",
        MusicState.Reconnecting => "Broke off, trying again…",
        MusicState.Paused => "Paused",
        _ when _viewModel.HasMusicTitle => _viewModel.MusicTitle,
        _ => Player.SourceName,
    };

    public void Resume() => _ = Player.ResumeAsync();

    private void Pause()
    {
        _isInterrupted = false;
        Player.Pause();
        if (Player.State == MusicState.Paused)
        {
            // Paused by a call before, the player tells nothing new
            LeaveFocus();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.MusicTitle))
        {
            Show();
        }
        else if (e.PropertyName is nameof(MainViewModel.State) or nameof(MainViewModel.IsReconnecting)
            && Player.State != MusicState.Stopped && _viewModel is { State: SessionState.Disconnected })
        {
            // Later: a lost session is told as ended just before the tries to sign in again begin
            Dispatcher.UIThread.Post(() =>
            {
                if (_viewModel is { State: SessionState.Disconnected, IsReconnecting: false })
                {
                    Player.Stop();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void OnChanged()
    {
        if (Player.State == MusicState.Playing)
        {
            TakeFocus();
        }
        else if (Player.State is not (MusicState.Connecting or MusicState.Reconnecting) && _isInterrupted == false)
        {
            LeaveFocus();
        }

        Show();
    }

    private void TakeFocus()
    {
        _isInterrupted = false;
        if (_hasFocus)
        {
            return;
        }

        _hasFocus = _audio?.RequestAudioFocus(_focus) == AudioFocusRequest.Granted;
        if (_hasFocus)
        {
            Application.Context.RegisterReceiver(_unplugged, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
        }
        else
        {
            // Somebody is on the phone
            Player.Pause();
        }
    }

    private void LeaveFocus()
    {
        if (_hasFocus)
        {
            _hasFocus = false;
            _audio?.AbandonAudioFocusRequest(_focus);
            Application.Context.UnregisterReceiver(_unplugged);
        }
    }

    private void OnFocusChanged(AudioFocus change)
    {
        DiagnosticsHub.Record("parcel-music", "Android's word on the sound.", new { change = change.ToString() });
        switch (change)
        {
            case AudioFocus.Loss:
                Pause();
                break;
            case AudioFocus.LossTransient:
                // A call: the music comes back by itself
                _isInterrupted |= Player.State is MusicState.Playing or MusicState.Reconnecting;
                Player.Pause();
                break;
            case AudioFocus.Gain when _isInterrupted:
                _isInterrupted = false;
                Resume();
                break;
        }
    }

    /// <summary>The controls Android draws among its own, while there is something to control.</summary>
    private void Show()
    {
        if (Player.State is not (MusicState.Connecting or MusicState.Playing or MusicState.Reconnecting or MusicState.Paused))
        {
            PhoneNotifications.Manager?.Cancel(NotificationId);
            _session?.Release();
            _session = null;
            return;
        }

        var context = Application.Context;
        if (_session is null)
        {
            _session = new MediaSession(context, "FopSLop music");
            _session.SetCallback(new Buttons(Resume, Pause, Player.Stop));
            _session.Active = true;
        }

        var isPaused = Player.State == MusicState.Paused;
        var title = Title.Length > 0 ? Title : "Music";
        _session.SetMetadata(new MediaMetadata.Builder()
            .PutString(MediaMetadata.MetadataKeyTitle, title)!
            .PutString(MediaMetadata.MetadataKeyArtist, title == Player.SourceName ? "Second Life" : Player.SourceName)!
            .Build());
        _session.SetPlaybackState(new PlaybackState.Builder()
            .SetActions(PlaybackState.ActionPlay | PlaybackState.ActionPause | PlaybackState.ActionPlayPause | PlaybackState.ActionStop)!
            .SetState(isPaused ? PlaybackStateCode.Paused : Player.State == MusicState.Playing ? PlaybackStateCode.Playing : PlaybackStateCode.Buffering, PlaybackState.PlaybackPositionUnknown, 1f)!
            .Build());
        PhoneNotifications.Manager?.Notify(NotificationId, new Notification.Builder(context, PhoneNotifications.SessionChannel)
            .SetSmallIcon(Android.Resource.Drawable.IcMediaPlay)!
            .SetContentTitle(title)!
            .SetContentText(Player.SourceName)!
            .SetContentIntent(PhoneNotifications.OpenApp(context, null))!
            .SetStyle(new Notification.MediaStyle().SetMediaSession(_session.SessionToken))!
            .SetOngoing(isPaused == false)!
            .SetOnlyAlertOnce(true)!
            .Build());
    }

    private sealed class Unplugged(Action pulled) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => pulled();
    }

    private sealed class FocusListener(Action<AudioFocus> changed) : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        public void OnAudioFocusChange(AudioFocus focusChange) => changed(focusChange);
    }

    private sealed class Buttons(Action play, Action pause, Action stop) : MediaSession.Callback
    {
        public override void OnPlay() => play();

        public override void OnPause() => pause();

        public override void OnStop() => stop();
    }
}
