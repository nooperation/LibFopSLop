using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LibFopSLop.Phone;

/// <summary>
/// At the top of every page while the user is in voice: who talks, the microphone, and the way out. A tap on the line opens
/// the page of the voice. Over the 3D world it is there for calls only, as the microphone has its place among the buttons.
/// </summary>
internal sealed class VoiceBar : Border
{
    private readonly PhoneVoice _voice;
    private readonly bool _isOverWorld;
    private readonly TextBlock _text = PhoneStyle.Line(brush: PhoneStyle.Dark.Ink, size: 14);
    private readonly Button _line;
    private readonly Button _leave;
    private bool? _isCall;

    public VoiceBar(PhoneVoice voice, Action open, bool isOverWorld = false)
    {
        _voice = voice;
        _isOverWorld = isOverWorld;
        Background = PhoneStyle.Strip;
        CornerRadius = new CornerRadius(28);
        Padding = new Thickness(4);
        MaxWidth = 480;
        _line = new Button
        {
            Content = _text,
            MinHeight = PhoneStyle.TouchHeight,
            Padding = new Thickness(8, 0),
            Background = Brushes.Transparent,
            BorderThickness = default,
            Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _line.Click += (_, _) => open();
        _leave = PhoneStyle.IconButton(PhoneIcons.Close, "Leave voice", voice.Leave, PhoneStyle.Dark.Ink);
        _leave.Focusable = false;
        var content = new DockPanel { HorizontalSpacing = 4 };
        var microphone = new MicrophoneButton(voice, PhoneStyle.TouchHeight, PhoneStyle.Dark.Raised, PhoneStyle.Dark.Ink) { IsVisible = isOverWorld == false };
        DockPanel.SetDock(microphone, Dock.Left);
        DockPanel.SetDock(_leave, Dock.Right);
        content.Children.Add(microphone);
        content.Children.Add(_leave);
        content.Children.Add(_line);
        Child = content;
        Show();
        AttachedToVisualTree += (_, _) =>
        {
            voice.Changed += Show;
            Show();
        };
        DetachedFromVisualTree += (_, _) => voice.Changed -= Show;
    }

    private void Show()
    {
        var isCall = _voice.IsInCall;
        IsVisible = _voice.IsPageOpen == false && (isCall || (_isOverWorld == false && _voice.IsJoined));
        if (IsVisible == false)
        {
            return;
        }

        var text = _voice.Text;
        if (_text.Text != text)
        {
            _text.Text = text;
            AutomationProperties.SetName(_line, $"{text}, more about voice");
        }

        if (_isCall != isCall)
        {
            _isCall = isCall;
            _leave.Content = PhoneIcons.Draw(isCall ? PhoneIcons.HangUp : PhoneIcons.Close, brush: isCall ? PhoneStyle.OnAccent : PhoneStyle.Dark.Ink);
            _leave.Background = isCall ? PhoneStyle.Badge : Brushes.Transparent;
            AutomationProperties.SetName(_leave, isCall ? "Hang up" : "Leave voice");
        }
    }
}
