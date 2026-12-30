using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>The process as Android sees it. It outlives its activity: the screen may go and come back.</summary>
[Application]
public sealed class PhoneApplication(nint javaReference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<PhoneApp>(javaReference, transfer)
{
    // The interface needs little; by default 28 MB may be kept. A screen of the map is 10.
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder)
        .With(new SkiaOptions { MaxGpuResourceSizeBytes = 16 * 1024 * 1024 });

    public override void OnCreate()
    {
        // Before anything else, so a failure during start-up is reported too
        CrashReporter.Install();
        base.OnCreate();
    }
}
