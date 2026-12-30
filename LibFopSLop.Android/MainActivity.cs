using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;

namespace LibFopSLop.Phone;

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
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>For what Android wants asked by an activity.</summary>
    internal static MainActivity? Current { get; private set; }

    /// <summary>Whether the phone is set to dark. Dark until it is known, as the app was before it had two looks.</summary>
    internal static bool IsNight { get; private set; } = true;

    private static bool IsNightIn(Android.Content.Res.Configuration? configuration) =>
        configuration is null || (configuration.UiMode & Android.Content.Res.UiMode.NightMask) != Android.Content.Res.UiMode.NightNo;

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
            OpenConversation(Intent);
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

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenConversation(intent);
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

        // Android can keep a closed activity for long. It would keep its screen, with all that was drawn on it.
        Content = null;
        base.OnDestroy();
    }

    /// <summary>The notification of a message or a notice was tapped.</summary>
    private static void OpenConversation(Intent? intent)
    {
        if (Guid.TryParse(intent?.GetStringExtra(PhoneNotifications.ConversationExtra), out var conversation))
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
