using System.ComponentModel;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>
/// Keeps the app running behind others for as long as somebody is signed in. Without it Android halts the process a few
/// seconds after it has left the screen, and the region drops an avatar that no longer answers.
/// </summary>
[Service(Name = "org.libfopslop.viewer.SessionService", Exported = false, ForegroundServiceType = ForegroundService.TypeSpecialUse | ForegroundService.TypeMicrophone)]
[Property("android.app.PROPERTY_SPECIAL_USE_FGS_SUBTYPE", Value = "Keeps the user's live connection to the Second Life grid, which ends when it is not answered within a minute.")]
public sealed class SessionService : Service
{
    private const string SignOutAction = "org.libfopslop.viewer.SIGN_OUT";
    private const string MicrophoneAction = "org.libfopslop.viewer.MICROPHONE";
    private const string LeaveVoiceAction = "org.libfopslop.viewer.LEAVE_VOICE";
    private const int NotificationId = 1;

    private static MainViewModel? s_viewModel;
    private static SessionService? s_running;
    private static bool s_isStarting;

    private PowerManager.WakeLock? _wakeLock;
    private bool _hasMicrophone;

    // Also between the tries to sign in again: a service may not be started from behind other apps
    private static bool IsWanted => s_viewModel is { } viewModel && (viewModel.State != SessionState.Disconnected || viewModel.IsReconnecting);

    /// <summary>From now on the service runs whenever there is a session to keep.</summary>
    public static void Follow(MainViewModel viewModel)
    {
        s_viewModel = viewModel;
        viewModel.PropertyChanged += OnChanged;
    }

    /// <summary>Shows the notification again: one from before the permission was given is never shown.</summary>
    public static void Refresh() => Dispatcher.UIThread.Post(Update, DispatcherPriority.Background);

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        s_isStarting = false;
        s_running = this;
        // Always, and first: Android ends an app that was asked to and does not
        Show();
        switch (intent?.Action)
        {
            case SignOutAction:
                SignOut();
                break;
            case MicrophoneAction when PhoneApp.Voice is { } voice:
                _ = voice.SetMicrophoneAsync(voice.IsMicrophoneOn == false);
                break;
            case LeaveVoiceAction:
                PhoneApp.Voice?.Leave();
                break;
        }

        if (IsWanted == false)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        if (_wakeLock is null && GetSystemService(PowerService) is PowerManager power)
        {
            // The region is answered with the screen off too
            _wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "fopslop:session");
            _wakeLock?.SetReferenceCounted(false);
            _wakeLock?.Acquire();
        }

        return StartCommandResult.NotSticky;
    }

    /// <summary>
    /// Whoever talks is heard behind other apps too, which Android allows only a service that says so, and one that said it
    /// while the app was on the screen. Before Android 14 it goes by what the manifest says.
    /// </summary>
    private void Show()
    {
        var notification = Describe();
        if (OperatingSystem.IsAndroidVersionAtLeast(34) == false)
        {
            StartForeground(NotificationId, notification);
            return;
        }

        var wantsMicrophone = PhoneApp.Voice is { NeedsMicrophoneBehind: true };
        try
        {
            StartForeground(NotificationId, notification, wantsMicrophone ? ForegroundService.TypeSpecialUse | ForegroundService.TypeMicrophone : ForegroundService.TypeSpecialUse);
            _hasMicrophone = wantsMicrophone;
        }
        catch (Java.Lang.Exception exception) when (wantsMicrophone)
        {
            // Asked for from behind other apps: it stays without until the app is seen again
            _hasMicrophone = false;
            DiagnosticsHub.Record("session-service", "Android did not let the service have the microphone.", new { exception.Message });
            StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        }
    }

    /// <summary>Swiped away from the list of apps: that is meant as leaving.</summary>
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        SignOut();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        _wakeLock?.Release();
        _wakeLock = null;
        if (ReferenceEquals(s_running, this))
        {
            s_running = null;
        }

        base.OnDestroy();
    }

    private static void SignOut()
    {
        if (s_viewModel is not { } viewModel)
        {
            return;
        }

        viewModel.StopReconnecting();
        if (viewModel.DisconnectCommand.CanExecute(null))
        {
            viewModel.DisconnectCommand.Execute(null);
        }
    }

    private static void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.State) or nameof(MainViewModel.IsReconnecting) or nameof(MainViewModel.RegionSummary))
        {
            // Later: a lost session is told as ended just before the tries to sign in again begin
            Refresh();
        }
    }

    private static void Update()
    {
        if (IsWanted == false)
        {
            s_running?.StopSelf();
            return;
        }

        if (s_running is { } running)
        {
            if (PhoneApp.Voice is { } voice && voice.NeedsMicrophoneBehind != running._hasMicrophone)
            {
                running.Show();
            }
            else
            {
                PhoneNotifications.Manager?.Notify(NotificationId, running.Describe());
            }

            return;
        }

        if (s_isStarting)
        {
            return;
        }

        try
        {
            s_isStarting = true;
            var context = Application.Context;
            context.StartForegroundService(new Intent(context, typeof(SessionService)));
        }
        catch (Java.Lang.IllegalStateException exception)
        {
            // Signed in from behind other apps: it works until Android halts the app
            s_isStarting = false;
            DiagnosticsHub.Record("session-service", "Android did not let the service start.", new { exception.Message });
        }
    }

    private Notification Describe()
    {
        var text = s_viewModel switch
        {
            { State: SessionState.Connected } viewModel => viewModel.RegionSummary,
            { IsReconnecting: true } viewModel => viewModel.ReconnectText,
            { } viewModel => viewModel.StatusDetail,
            _ => string.Empty,
        };
        var title = s_viewModel is { State: SessionState.Connected } ? "Signed in to Second Life" : "FopSLop Viewer";
        var notification = new Notification.Builder(this, PhoneNotifications.SessionChannel)
            .SetSmallIcon(PhoneNotifications.StatusIcon)!
            .SetContentIntent(PhoneNotifications.OpenApp(this, null))!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!;
        if (PhoneApp.Voice is { IsJoined: true } voice)
        {
            title = voice.IsInCall ? s_viewModel!.VoiceCallText : "In voice nearby";
            text = voice.IsMicrophoneOn ? "Your microphone is on" : "Your microphone is off";
            if (voice.NeedsMicrophoneBehind)
            {
                notification.AddAction(ActionOf(voice.IsMicrophoneOn ? "Microphone off" : "Microphone on", MicrophoneAction));
            }

            notification.AddAction(ActionOf(voice.IsInCall ? "Hang up" : "Leave voice", LeaveVoiceAction));
        }

        return notification
            .SetContentTitle(title)!
            .SetContentText(text)!
            .AddAction(ActionOf("Sign out", SignOutAction))!
            .Build()!;
    }

    private Notification.Action ActionOf(string label, string action) =>
        new Notification.Action.Builder(null, label, PendingIntent.GetService(this, 0, new Intent(this, typeof(SessionService)).SetAction(action), PendingIntentFlags.Immutable)).Build()!;
}
