using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace LibFopSLop.Phone;

/// <summary>
/// Opens and closes the microphone with a tap; held down it is open for as long. In the app's colour while others can hear
/// the user, wherever it stands.
/// </summary>
internal sealed class MicrophoneButton : Decorator
{
    private static readonly TimeSpan s_holding = TimeSpan.FromMilliseconds(400);

    private readonly PhoneVoice _voice;
    private readonly Button _button;
    private readonly IBrush _resting;
    private readonly IBrush _restingInk;
    private readonly DispatcherTimer _hold;
    private bool _ignoresTap;
    private bool? _shown;

    public MicrophoneButton(PhoneVoice voice, double size, IBrush resting, IBrush restingInk)
    {
        _voice = voice;
        _resting = resting;
        _restingInk = restingInk;
        _button = PhoneStyle.RoundButton(PhoneIcons.MicrophoneOff, string.Empty, Toggle, Held);
        _button.Width = _button.Height = size;
        _button.CornerRadius = new CornerRadius(size / 2);
        _hold = new DispatcherTimer { Interval = s_holding };
        _hold.Tick += (_, _) =>
        {
            _hold.Stop();
            _ignoresTap = true;
            MainActivity.Buzz();
            _ = _voice.HoldMicrophoneAsync();
        };
        Child = _button;
        Show();
        AttachedToVisualTree += (_, _) =>
        {
            voice.Changed += Show;
            Show();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            voice.Changed -= Show;
            _hold.Stop();
            voice.LetGoOfMicrophone();
        };
    }

    private void Toggle()
    {
        if (_ignoresTap)
        {
            // The end of holding it
            _ignoresTap = false;
            return;
        }

        _ = _voice.SetMicrophoneAsync(_voice.IsMicrophoneOn == false);
    }

    private void Held(bool isDown)
    {
        _hold.Stop();
        if (isDown)
        {
            _ignoresTap = false;
            if (_voice.IsMicrophoneOn == false && MainActivity.MayUseMicrophone)
            {
                _hold.Start();
            }
        }
        else
        {
            _voice.LetGoOfMicrophone();
        }
    }

    private void Show()
    {
        var isOn = _voice.IsMicrophoneOn;
        if (_shown == isOn)
        {
            return;
        }

        _shown = isOn;
        _button.Content = PhoneIcons.Draw(isOn ? PhoneIcons.Microphone : PhoneIcons.MicrophoneOff, brush: isOn ? PhoneStyle.OnAccent : _restingInk);
        _button.Background = isOn ? PhoneStyle.Talking : _resting;
        AutomationProperties.SetName(_button, isOn ? "Microphone, on, others can hear you" : "Microphone, off");
    }
}
