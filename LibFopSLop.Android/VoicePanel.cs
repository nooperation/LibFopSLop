using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Phone;

/// <summary>Everything about the voice the user is in: how it stands, the microphone, where it is heard, and who takes part.</summary>
internal sealed class VoicePanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly PhoneVoice _voice;
    private readonly CardStack _cards;
    private readonly PersonPages _pages;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly ProgressBar _level = new() { Minimum = 0, Maximum = 1, Height = 4, MinWidth = 0, Margin = new Thickness(56, 0, 16, 8) };
    private readonly Dictionary<Guid, Button> _people = [];
    private Button? _state;
    private Button? _microphone;
    private string _shown = string.Empty;

    public VoicePanel(MainViewModel viewModel, PhoneVoice voice, CardStack cards, PersonPages pages, Action close)
    {
        _viewModel = viewModel;
        _voice = voice;
        _cards = cards;
        _pages = pages;
        // The row over it says it in words
        AutomationProperties.SetAccessibilityView(_level, AccessibilityView.Raw);
        Child = PhoneStyle.PageOf("Voice", close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            voice.Changed += Show;
            voice.SetPageOpen(true);
            _ = viewModel.LoadSelfPictureAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            voice.Changed -= Show;
            voice.SetPageOpen(false);
        };
    }

    private bool IsIn => _voice.IsInCall || _voice.IsNearby;

    private void Show()
    {
        var others = _voice.Others.Select(person => (Person: person, Name: _voice.NameOf(person.AgentId))).OrderBy(static other => other.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        // What makes other rows; how they stand changes in them
        var shown = $"{_voice.IsOn}|{_voice.IsWaiting}|{_viewModel.SelfPicture?.GetHashCode()}|{IsIn}|{_voice.IsInCall}|{VoiceRoute.Current?.Name}|{_voice.IsMicrophoneOn}|{string.Join(',', others.Select(static other => other.Person.AgentId + other.Name))}";
        if (shown != _shown)
        {
            if (_list.Children.OfType<Button>().Any(static row => row.IsPressed))
            {
                // Rows must not be changed for others under a finger
                return;
            }

            _shown = shown;
            Fill(others);
        }

        if (_state is not null)
        {
            Tell(_state, _voice.IsInCall ? "Call" : "Voice nearby", _voice.Text);
        }

        if (_microphone is not null)
        {
            Tell(_microphone, "Microphone", MicrophoneText);
            _level.Value = Math.Clamp(_viewModel.VoiceMicLevel, 0, 1);
        }

        foreach (var (person, name) in others)
        {
            if (_people.TryGetValue(person.AgentId, out var row))
            {
                Tell(row, name, StateOf(person));
            }
        }
    }

    private string MicrophoneText => _voice.IsMicrophoneOn == false ? "Off, nobody hears you"
        : _voice.IsConnected ? "On, others can hear you" : "On as soon as voice is there";

    private string StateOf(VoiceParticipantState person) => _viewModel.IsVoiceSpeakerMuted(person.AgentId) ? "Muted by you"
        : person.IsModeratorMuted ? "Turned off by a moderator"
        : person.IsSpeaking ? "Talking" : "Listening";

    private static void Tell(Button row, string title, string detail)
    {
        if (row.AboutOf() is { } about && about.Text != detail)
        {
            about.Text = detail;
            AutomationProperties.SetName(row, $"{title}, {detail}");
        }
    }

    private void Fill((VoiceParticipantState Person, string Name)[] others)
    {
        _list.Children.Clear();
        _people.Clear();
        _state = _microphone = null;
        if (_voice.IsOn == false)
        {
            Say("Voice is off in the settings.");
            return;
        }

        if (_voice.IsWaiting)
        {
            Say("Voice comes back as soon as you are signed in again.");
            return;
        }

        if (IsIn == false)
        {
            Say("Hear the people around you and talk with them. They hear you only while your microphone is on.");
            var join = PhoneStyle.Button("Join voice nearby", _voice.JoinNearby, isMain: true);
            join.Margin = new Thickness(16, 8);
            _list.Children.Add(join);
            return;
        }

        // It leads nowhere, and is a row to look like the others
        _state = PhoneStyle.Row(_voice.IsInCall ? PhoneIcons.Phone : PhoneIcons.Headset, _voice.IsInCall ? "Call" : "Voice nearby", _voice.Text, static () => { });
        _state.IsHitTestVisible = false;
        _list.Children.Add(_state);
        var isOn = _voice.IsMicrophoneOn;
        _microphone = PhoneStyle.Row(isOn ? PhoneIcons.Microphone : PhoneIcons.MicrophoneOff, "Microphone", MicrophoneText, () => _ = _voice.SetMicrophoneAsync(_voice.IsMicrophoneOn == false), PhoneStyle.Switch(isOn));
        _list.Children.Add(_microphone);
        if (isOn)
        {
            _list.Children.Add(_level);
        }

        if (VoiceRoute.Current is { } outlet)
        {
            _list.Children.Add(PhoneStyle.Row(outlet.Kind == VoiceOutletKind.Headset ? PhoneIcons.Headset : PhoneIcons.Loud, "You hear it from", outlet.Name, ChooseOutlet, PhoneIcons.Draw(PhoneIcons.Next, brush: PhoneStyle.Quiet)));
        }

        _list.Children.Add(PhoneStyle.Heading($"In voice ({others.Length + 1})"));
        _list.Children.Add(PersonRow("You", _viewModel.SelfName, _viewModel.SelfPicture, () => _pages.OpenProfile(_viewModel.SelfId, _viewModel.SelfName)));
        foreach (var (person, name) in others)
        {
            var row = PersonRow(name, StateOf(person), null, () => _cards.Show(PersonMenu.For(_viewModel, person.AgentId, name, _pages)));
            _people[person.AgentId] = row;
            _list.Children.Add(row);
        }

        var leave = PhoneStyle.Row(_voice.IsInCall ? PhoneIcons.HangUp : PhoneIcons.Close, _voice.IsInCall ? "Hang up" : "Leave voice", string.Empty, _voice.Leave, brush: PhoneStyle.Trouble);
        leave.Margin = new Thickness(0, 16, 0, 0);
        _list.Children.Add(leave);
    }

    private static Button PersonRow(string name, string detail, Bitmap? picture, Action pressed)
    {
        var row = PhoneStyle.Row(null, name, detail, pressed);
        var head = PersonMenu.Picture(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", PhoneStyle.Raised, picture);
        DockPanel.SetDock(head, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, head);
        return row;
    }

    private void ChooseOutlet() => _cards.Show(new PhoneCard(nameof(ChooseOutlet), "Hear it from", string.Empty,
        [.. VoiceRoute.Outlets.Select(static outlet => new CardChoice(outlet.Name, () => VoiceRoute.Choose(outlet)) { Icon = outlet == VoiceRoute.Current ? PhoneIcons.Chosen : PhoneIcons.NotChosen })]) { IsMenu = true });

    private void Say(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        _list.Children.Add(line);
    }

    /// <summary>How loud somebody's voice is here, and whether it is heard at all. Kept for this person.</summary>
    public static PhoneCard VoiceOf(MainViewModel viewModel, Guid id, string name)
    {
        var isMuted = viewModel.IsVoiceSpeakerMuted(id);
        var slider = new PhoneStyle.PlainSlider { Minimum = 0, Maximum = 100, Value = viewModel.GetVoiceSpeakerVolume(id) * 100, MinHeight = PhoneStyle.TouchHeight, IsVisible = isMuted == false };
        AutomationProperties.SetName(slider, $"Volume of {name}");
        slider.ValueChanged += (_, e) => viewModel.SetVoiceSpeakerVolume(id, e.NewValue / 100);
        return new PhoneCard(nameof(VoiceOf), $"The voice of {name}", isMuted ? "You do not hear them." : "How loud you hear them; the middle is normal.",
            [new CardChoice(isMuted ? "Hear them again" : "Mute their voice", () => _ = viewModel.ToggleVoiceSpeakerMuteAsync(id, name)) { Icon = isMuted ? PhoneIcons.Loud : PhoneIcons.MicrophoneOff }],
            Extra: slider) { IsMenu = true };
    }
}
