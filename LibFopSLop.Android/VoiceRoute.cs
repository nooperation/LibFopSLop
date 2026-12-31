using Android.App;
using Android.Content;
using Android.Media;
using Android.OS;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>Where the voices of a talk come from.</summary>
internal enum VoiceOutletKind
{
    Loudspeaker,
    Earpiece,
    Headset,
}

/// <param name="Id">Android's number of the device, 0 where the phone only knows loudspeaker or not.</param>
internal sealed record VoiceOutlet(int Id, VoiceOutletKind Kind, string Name);

/// <summary>
/// Tells Android that the user talks with others, as any app for calls does: the microphone of a headset is used, the volume
/// keys set the volume of calls, other apps stop their music, and a telephone call silences this one. Who only listens needs
/// none of it. Used on the main thread; what the sound threads read is volatile.
/// </summary>
internal static class VoiceRoute
{
    private static readonly AudioManager? s_audio = Application.Context.GetSystemService(Context.AudioService) as AudioManager;
    private static readonly AudioFocusRequestClass s_focus = new AudioFocusRequestClass.Builder(AudioFocus.GainTransient)
        .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.VoiceCommunication)!.SetContentType(AudioContentType.Speech)!.Build()!)!
        .SetOnAudioFocusChangeListener(new FocusListener())!
        .Build()!;

    private static volatile bool s_isTalking;
    private static volatile bool s_isInterrupted;
    // Asked for in the middle of a telephone call it is refused, and nothing tells when that is over
    private static bool s_isRefused;
    private static DeviceWatch? s_devices;
    private static VoiceOutlet? s_chosen;
    private static PowerManager.WakeLock? s_atEar;

    /// <summary>What it is now, or what there is to choose from, has changed.</summary>
    public static event Action? Changed;

    public static bool IsTalking => s_isTalking;

    /// <summary>A telephone call, or a call in another app, has the sound.</summary>
    public static bool IsInterrupted => s_isInterrupted;

    public static VoiceOutlet? Current { get; private set; }

    /// <summary>What voices can come from now: the loudspeaker first, then the earpiece and whatever is plugged in or connected.</summary>
    public static IReadOnlyList<VoiceOutlet> Outlets
    {
        get
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31) == false)
            {
                return [new VoiceOutlet(0, VoiceOutletKind.Loudspeaker, "Loudspeaker"), new VoiceOutlet(1, VoiceOutletKind.Earpiece, "Earpiece or headset")];
            }

            return [.. (s_audio?.AvailableCommunicationDevices ?? []).Select(OutletOf).OfType<VoiceOutlet>().OrderBy(static outlet => outlet.Kind)];
        }
    }

    public static void Start()
    {
        if (s_isTalking || s_audio is null)
        {
            return;
        }

        s_isTalking = true;
        AskForSound();
        s_audio.Mode = Mode.InCommunication;
        s_audio.RegisterAudioDeviceCallback(s_devices = new DeviceWatch(), null);
        Apply();
        DiagnosticsHub.Record("voice-route", "Talking.", new { to = Current?.Name, outlets = Outlets.Select(static outlet => outlet.Name).ToArray(), isInterrupted = s_isInterrupted });
    }

    public static void Stop()
    {
        if (s_isTalking == false || s_audio is null)
        {
            return;
        }

        s_isTalking = false;
        s_isInterrupted = false;
        s_isRefused = false;
        s_chosen = null;
        s_audio.UnregisterAudioDeviceCallback(s_devices);
        s_devices = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            s_audio.ClearCommunicationDevice();
        }
        else
        {
            UseLoudspeaker(false);
        }

        s_audio.Mode = Mode.Normal;
        s_audio.AbandonAudioFocusRequest(s_focus);
        Current = null;
        KeepDarkAtEar(false);
        DiagnosticsHub.Record("voice-route", "Not talking any more.");
        Changed?.Invoke();
    }

    /// <summary>Called every few seconds while the user talks.</summary>
    public static void AskAgain()
    {
        if (s_isTalking && s_isRefused)
        {
            AskForSound();
        }
    }

    private static void AskForSound()
    {
        s_isRefused = s_audio!.RequestAudioFocus(s_focus) != AudioFocusRequest.Granted;
        s_isInterrupted = s_isRefused;
    }

    public static void Choose(VoiceOutlet outlet)
    {
        s_chosen = outlet;
        Apply();
    }

    /// <summary>What was chosen while it is there, else a headset, else the loudspeaker: the phone is looked at, not held to the ear.</summary>
    private static void Apply()
    {
        if (s_isTalking == false || s_audio is null)
        {
            return;
        }

        var outlets = Outlets;
        if (s_chosen is not null && outlets.Contains(s_chosen) == false)
        {
            s_chosen = null;
        }

        var wanted = s_chosen ?? outlets.LastOrDefault(static outlet => outlet.Kind == VoiceOutletKind.Headset) ?? outlets.FirstOrDefault();
        if (wanted is not null && wanted != Current)
        {
            var isTaken = true;
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                isTaken = s_audio.AvailableCommunicationDevices.FirstOrDefault(device => device.Id == wanted.Id) is { } device && s_audio.SetCommunicationDevice(device);
            }
            else
            {
                UseLoudspeaker(wanted.Kind == VoiceOutletKind.Loudspeaker);
            }

            DiagnosticsHub.Record("voice-route", isTaken ? "Voices come from there." : "Android refused it.", new { wanted.Name, kind = wanted.Kind.ToString() });
            if (isTaken)
            {
                Current = wanted;
                KeepDarkAtEar(wanted.Kind == VoiceOutletKind.Earpiece);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Android before 12 knows only this, and a headset where a wire leads to one.</summary>
    private static void UseLoudspeaker(bool isOn)
    {
#pragma warning disable CA1422
        s_audio!.SpeakerphoneOn = isOn;
#pragma warning restore CA1422
    }

    /// <summary>With the phone at the ear the cheek must not tap anything.</summary>
    private static void KeepDarkAtEar(bool isOn)
    {
        if (isOn && s_atEar is null && Application.Context.GetSystemService(Context.PowerService) is PowerManager power
            && power.IsWakeLockLevelSupported((int)WakeLockFlags.ProximityScreenOff))
        {
            s_atEar = power.NewWakeLock(WakeLockFlags.ProximityScreenOff, "fopslop:ear");
            s_atEar?.Acquire();
        }
        else if (isOn == false)
        {
            s_atEar?.Release();
            s_atEar = null;
        }
    }

    private static VoiceOutlet? OutletOf(AudioDeviceInfo device) => device.Type switch
    {
        AudioDeviceType.BuiltinSpeaker => new VoiceOutlet(device.Id, VoiceOutletKind.Loudspeaker, "Loudspeaker"),
        AudioDeviceType.BuiltinEarpiece => new VoiceOutlet(device.Id, VoiceOutletKind.Earpiece, "Earpiece"),
        AudioDeviceType.WiredHeadset or AudioDeviceType.WiredHeadphones => new VoiceOutlet(device.Id, VoiceOutletKind.Headset, "Headphones"),
        AudioDeviceType.BuiltinSpeakerSafe or AudioDeviceType.BuiltinMic => null,
        _ => new VoiceOutlet(device.Id, VoiceOutletKind.Headset, device.ProductName is { Length: > 0 } name ? name : "Headset"),
    };

    private static void OnFocusChanged(AudioFocus change)
    {
        DiagnosticsHub.Record("voice-route", "Android's word on the sound.", new { change = change.ToString() });
        // Lost for good it is to an app that plays something, which can sound together with a talk; a call takes it for a time
        if (change is AudioFocus.Gain or AudioFocus.LossTransient)
        {
            s_isInterrupted = s_isTalking && change != AudioFocus.Gain;
            Changed?.Invoke();
        }
    }

    private sealed class FocusListener : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        public void OnAudioFocusChange(AudioFocus focusChange) => Dispatcher.UIThread.Post(() => OnFocusChanged(focusChange));
    }

    private sealed class DeviceWatch : AudioDeviceCallback
    {
        private bool _hasBegun;

        public override void OnAudioDevicesAdded(AudioDeviceInfo[]? addedDevices)
        {
            // The first time these are the ones that were there already
            var isNew = _hasBegun && (addedDevices ?? []).Any(static device => device.IsSink && OutletOf(device) is { Kind: VoiceOutletKind.Headset });
            _hasBegun = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (isNew)
                {
                    // Whoever puts a headset on means to use it
                    s_chosen = null;
                }

                Apply();
            });
        }

        public override void OnAudioDevicesRemoved(AudioDeviceInfo[]? removedDevices) => Dispatcher.UIThread.Post(Apply);
    }
}
