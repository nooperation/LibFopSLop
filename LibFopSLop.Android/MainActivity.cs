using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>What the user answered when Android asked them for something.</summary>
internal enum PermissionAnswer
{
    Allowed,
    Refused,

    /// <summary>Android does not even ask any more.</summary>
    RefusedForGood,
}

/// <summary>The one screen. Turning the phone resizes it instead of starting it anew.</summary>
[Activity(
    Name = "org.libfopslop.viewer.MainActivity",
    Label = "FopSLop Viewer",
    Theme = "@style/Phone",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    // Avalonia draws on a surface of its own; what lies behind it is empty, and its renderer took 30 MB
    HardwareAccelerated = false,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density)]
// Links to places, people and groups, as web pages and other apps have them
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["secondlife", "x-grid-location-info"])]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["https", "http"], DataHosts = ["maps.secondlife.com", "slurl.com"], DataPathPrefix = "/secondlife/")]
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>For what Android wants asked by an activity.</summary>
    internal static MainActivity? Current { get; private set; }

    /// <summary>Whether the phone is set to dark. Dark until it is known, as the app was before it had two looks.</summary>
    internal static bool IsNight { get; private set; } = true;

    private static bool IsNightIn(Android.Content.Res.Configuration? configuration) =>
        configuration is null || (configuration.UiMode & Android.Content.Res.UiMode.NightMask) != Android.Content.Res.UiMode.NightNo;

    private const int MicrophoneRequest = 2;

    private TaskCompletionSource<PermissionAnswer>? _microphoneAnswer;

    internal static bool MayUseMicrophone =>
        Application.Context.CheckSelfPermission(Android.Manifest.Permission.RecordAudio) == Permission.Granted;

    /// <summary>The short shake that tells a finger was held long enough. Android leaves it out when the user has switched it off.</summary>
    internal static void Buzz() => Current?.Window?.DecorView.PerformHapticFeedback(FeedbackConstants.LongPress);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
#if PHONE_TEST
        TakeTestSettings();
#endif
        // Android starts the activity anew when the user changes it
        PhoneStyle.TextScale = Resources?.Configuration?.FontScale ?? 1;
        IsNight = IsNightIn(Resources?.Configuration);
        base.OnCreate(savedInstanceState);
#if PHONE_TEST
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
#endif
        // Made anew or opened from the list of recent apps it gets the old intent again, whose notification was dealt with
        if (savedInstanceState is null && Intent?.Flags.HasFlag(ActivityFlags.LaunchedFromHistory) != true)
        {
            OpenIntent(Intent);
        }
    }

    /// <summary>Light and dark change without a new activity; the app makes its screen again by itself.</summary>
    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        var isNight = IsNightIn(newConfig);
        if (isNight != IsNight)
        {
            IsNight = isNight;
            PhoneApp.FollowLook();
        }
    }

    /// <summary>Android asks; the app waits behind its question.</summary>
    internal Task<PermissionAnswer> AskForMicrophoneAsync()
    {
        if (_microphoneAnswer is { Task.IsCompleted: false } open)
        {
            return open.Task;
        }

        _microphoneAnswer = new TaskCompletionSource<PermissionAnswer>();
        RequestPermissions([Android.Manifest.Permission.RecordAudio], MicrophoneRequest);
        return _microphoneAnswer.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == MicrophoneRequest)
        {
            // Without any result the question was broken off, for example by turning to another app
            _microphoneAnswer?.TrySetResult(grantResults is [Permission.Granted, ..] ? PermissionAnswer.Allowed
                : grantResults.Length == 0 || ShouldShowRequestPermissionRationale(Android.Manifest.Permission.RecordAudio) ? PermissionAnswer.Refused
                : PermissionAnswer.RefusedForGood);
        }
    }

    /// <summary>The page of this app in the settings of Android.</summary>
    internal void OpenAppSettings() =>
        StartActivity(new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.FromParts("package", PackageName, null)));

    /// <summary>The keys at the side set how loud calls are, also while nobody talks in one.</summary>
    internal static void UseCallVolume(bool isOn)
    {
        if (Current is { } activity)
        {
            activity.VolumeControlStream = isOn ? Android.Media.Stream.VoiceCall : (Android.Media.Stream)Android.Media.AudioManager.UseDefaultStreamType;
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenIntent(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        Current = this;
        PhoneApp.SetInFront(true);
    }

    protected override void OnPause()
    {
        PhoneApp.SetInFront(false);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        // Nobody is left to answer
        _microphoneAnswer?.TrySetResult(PermissionAnswer.Refused);

        // Android can keep a closed activity for long. It would keep its screen, with all that was drawn on it.
        Content = null;
        base.OnDestroy();
    }

    /// <summary>The notification of a message or a notice was tapped, or a link in another app.</summary>
    private static void OpenIntent(Intent? intent)
    {
        if (intent?.Action == Intent.ActionView && intent.DataString is { Length: > 0 } link)
        {
            PhoneApp.OpenLink(link);
        }
        else if (intent?.GetBooleanExtra(PhoneNotifications.AnswerExtra, false) == true)
        {
            // Only once: the same intent comes again when the activity is made anew
            intent.RemoveExtra(PhoneNotifications.AnswerExtra);
            PhoneApp.AnswerCall();
        }
        else if (Guid.TryParse(intent?.GetStringExtra(PhoneNotifications.ConversationExtra), out var conversation))
        {
            PhoneApp.OpenConversation(conversation);
        }
        else if (Guid.TryParse(intent?.GetStringExtra(PhoneNotifications.NoticeExtra), out var notice))
        {
            PhoneApp.OpenNotice(notice);
        }
    }

    /// <summary>The world is watched without a touch for minutes; for text the phone may sleep as with any other app.</summary>
    public static void KeepScreenOn(bool isOn)
    {
#if !PHONE_TEST
        if (isOn)
        {
            Current?.Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        }
        else
        {
            Current?.Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        }
#endif
    }

    /// <summary>
    /// How often the screen shows a new picture while the world is drawn <paramref name="framesPerSecond"/> times a second.
    /// More often than needed costs power and shows nothing more. 0 leaves it to Android.
    /// </summary>
    internal static void LimitRefreshRate(int framesPerSecond)
    {
        if (Current?.Window is not { Attributes: { } attributes } window)
        {
            return;
        }

        var wanted = 0f;
        if (framesPerSecond > 0 && window.DecorView.Display is { } display && display.GetMode() is { } current)
        {
            // Another resolution would make the app's screen anew
            wanted = FramePacer.LowestRefreshRate(framesPerSecond, (display.GetSupportedModes() ?? [])
                .Where(mode => mode.PhysicalWidth == current.PhysicalWidth && mode.PhysicalHeight == current.PhysicalHeight)
                .Select(mode => mode.RefreshRate));
        }

        if (attributes.PreferredRefreshRate != wanted)
        {
            attributes.PreferredRefreshRate = wanted;
            window.Attributes = attributes;
        }
    }

#if PHONE_TEST
    /// <summary>
    /// adb shell am start -n org.libfopslop.viewer/... --es LIBFOPSLOP_WORLD_FIXTURE 1: what the environment is on a computer.
    /// The view model is made after this, so it sees them.
    /// </summary>
    private void TakeTestSettings()
    {
        if (Intent?.Extras is not { } extras)
        {
            return;
        }

        foreach (var name in extras.KeySet() ?? [])
        {
            if (name.StartsWith("LIBFOPSLOP_", StringComparison.Ordinal))
            {
                System.Environment.SetEnvironmentVariable(name, extras.GetString(name));
            }
        }
    }
#endif
}
