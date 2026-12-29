using Android.App;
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
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density)]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
#if PHONE_TEST
        TakeTestSettings();
#endif
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
    }

    protected override void OnResume()
    {
        base.OnResume();
        PhoneApp.SetInFront(true);
    }

    protected override void OnPause()
    {
        PhoneApp.SetInFront(false);
        base.OnPause();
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
