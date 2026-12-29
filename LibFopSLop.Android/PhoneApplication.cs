using Android.App;
using Android.Runtime;
using Avalonia.Android;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>The process as Android sees it. It outlives its activity: the screen may go and come back.</summary>
[Application]
public sealed class PhoneApplication(nint javaReference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<PhoneApp>(javaReference, transfer)
{
    public override void OnCreate()
    {
        // Before anything else, so a failure during start-up is reported too
        CrashReporter.Install();
        base.OnCreate();
    }
}
