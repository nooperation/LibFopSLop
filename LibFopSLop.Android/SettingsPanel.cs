using Android.Content;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>The settings a phone needs: what drawing may cost, sound, chat and the connection. Each takes hold at once.</summary>
internal sealed class SettingsPanel : Decorator
{
    private static readonly int[] s_distances = [32, 48, 64, 96, 128, 192, 256];
    private static readonly int[] s_frameRates = [30, 60, 0];

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly Action _openBlocked;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };

    public SettingsPanel(MainViewModel viewModel, CardStack cards, Action close, Action openBlocked)
    {
        _viewModel = viewModel;
        _cards = cards;
        _openBlocked = openBlocked;
        Child = PhoneStyle.PageOf("Settings", close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) => Fill();
        DetachedFromVisualTree += (_, _) => viewModel.Settings.Save();
    }

    private void Fill()
    {
        var settings = _viewModel.Settings;
        _list.Children.Clear();

        _list.Children.Add(PhoneStyle.Heading("Look"));
        Choice("Light or dark", LookText(settings.PhoneLook),
            [.. Enumerable.Range(0, 3).Select(look => (LookText(look), settings.PhoneLook == look, (Action)(() => SetLook(look))))]);

        _list.Children.Add(PhoneStyle.Heading("Chat"));
        _list.Children.Add(PhoneStyle.Row(null, "Notifications", "Which ones, in the settings of Android", OpenNotificationSettings, PhoneIcons.Draw(PhoneIcons.Next, brush: PhoneStyle.Quiet)));

        _list.Children.Add(PhoneStyle.Row(null, "Blocked", "People and objects you do not want to hear from", _openBlocked, PhoneIcons.Draw(PhoneIcons.Next, brush: PhoneStyle.Quiet)));

        _list.Children.Add(PhoneStyle.Heading("Sound"));
        Switch("Sound", "Everything the viewer plays", () => _viewModel.MuteAllAudio == false, isOn => _viewModel.MuteAllAudio = isOn == false);
        Volume("Volume", _viewModel.MasterVolumePercent, value => _viewModel.MasterVolumePercent = value);
        Volume("Music", _viewModel.MusicVolumePercent, value => _viewModel.MusicVolumePercent = value);
        Switch("Quiet behind other apps", "Message sounds and music go on", () => settings.MuteWhenMinimized, isOn => settings.MuteWhenMinimized = isOn);

        _list.Children.Add(PhoneStyle.Heading("Voice"));
        Switch("Voice", "Talk with people nearby and in calls", () => _viewModel.IsVoiceEnabled, isOn => _viewModel.IsVoiceEnabled = isOn);
        Switch("Hear people in the 3D world", "By itself, as soon as it is open", () => settings.JoinsVoiceInWorld, isOn => settings.JoinsVoiceInWorld = isOn);
        Volume("Voices", _viewModel.VoiceVolumePercent, value => _viewModel.VoiceVolumePercent = value);

        _list.Children.Add(PhoneStyle.Heading("3D world"));
        Switch("Open the app in the 3D world", "Off: in text only, which needs far less memory", () => settings.StartsInWorld, isOn => settings.StartsInWorld = isOn);
        Choice("Time of day", TimeText(_viewModel.WorldEnvironmentTime) + (_viewModel.WorldEnvironmentTime == 0 ? string.Empty : ", only for you"),
            [.. Enumerable.Range(0, 5).Select(time => (TimeText(time), _viewModel.WorldEnvironmentTime == time, (Action)(() => _viewModel.ChooseEnvironment(time))))]);
        Choice("Graphics", QualityText(),
            ("Lightest", _viewModel.WorldUltraLite, () => _viewModel.WorldUltraLite = true),
            ("Light", _viewModel is { WorldLiteMode: true, WorldUltraLite: false }, SetLight),
            ("Full, for strong phones", _viewModel.WorldLiteMode == false, () => _viewModel.WorldLiteMode = false));
        Choice("View distance", _viewModel.WorldDrawDistance == 0 ? "Automatic" : $"{_viewModel.WorldDrawDistance} m",
            [.. s_distances.Select(distance => ($"{distance} m", _viewModel.WorldDrawDistance == distance, (Action)(() => _viewModel.WorldDrawDistance = distance)))]);
        Choice("Frame rate", RateText(_viewModel.WorldMaximumFrameRate),
            [.. s_frameRates.Select(rate => (RateText(rate), _viewModel.WorldMaximumFrameRate == rate, (Action)(() => _viewModel.WorldMaximumFrameRate = rate)))]);
        Switch("Name tags", "Over the heads of others", () => _viewModel.WorldShowNameTags, isOn => _viewModel.WorldShowNameTags = isOn);
        Choice("Tapping twice", TapText(_viewModel.WorldDoubleClickAction),
            [.. Enumerable.Range(0, 3).Select(action => (TapText(action), _viewModel.WorldDoubleClickAction == action, (Action)(() => _viewModel.WorldDoubleClickAction = action)))]);
        Switch("Chat over the world", "The last lines, for a moment", () => settings.WorldChatLines != WorldChatLineChoice.None,
            isOn => settings.WorldChatLines = isOn ? WorldChatLineChoice.NearbyAndMessages : WorldChatLineChoice.None);

        _list.Children.Add(PhoneStyle.Heading("Connection"));
        Switch("Sign in again by itself", "After the connection was lost", () => _viewModel.ReconnectAutomatically, isOn => _viewModel.ReconnectAutomatically = isOn);

        var about = PhoneStyle.Text($"FopSLop Viewer {SupportInfo.ViewerVersion}", PhoneStyle.Quiet, 14);
        about.Margin = new Thickness(16, 24, 16, 0);
        _list.Children.Add(about);
    }

    private static string LookText(int look) => look switch
    {
        1 => "Light",
        2 => "Dark",
        _ => "As the phone is set",
    };

    private void SetLook(int look)
    {
        _viewModel.Settings.PhoneLook = look;
        _viewModel.Settings.Save();
        // The screen is made again in the other colours, with these settings open. Not from inside the tap that chose it.
        global::Avalonia.Threading.Dispatcher.UIThread.Post(static () => PhoneApp.FollowLook(isFromSettings: true));
    }

    private void SetLight()
    {
        _viewModel.WorldLiteMode = true;
        _viewModel.WorldUltraLite = false;
    }

    private string QualityText() => _viewModel.WorldUltraLite ? "Lightest" : _viewModel.WorldLiteMode ? "Light" : "Full";

    private static string TimeText(int time) => time switch
    {
        1 => "Sunrise",
        2 => "Midday",
        3 => "Sunset",
        4 => "Midnight",
        _ => "As it is there",
    };

    // Without a limit the phone takes about twice the power of 30 a second
    private static string RateText(int rate) => rate switch
    {
        0 => "No limit, uses the most battery",
        <= 30 => $"{rate} a second, saves battery",
        _ => $"{rate} a second, smoother",
    };

    private static string TapText(int action) => action switch
    {
        1 => "Walks there",
        2 => "Teleports there",
        _ => "Does nothing",
    };

    /// <summary>A row that tells what is set; a tap brings up what it can be set to.</summary>
    private void Choice(string title, string now, params (string Label, bool IsNow, Action Set)[] choices) =>
        _list.Children.Add(PhoneStyle.Row(null, title, now, () => _cards.Show(new PhoneCard(title, title, string.Empty,
            [.. choices.Select(choice => new CardChoice(choice.Label, () =>
            {
                choice.Set();
                Fill();
            }) { Icon = choice.IsNow ? PhoneIcons.Chosen : PhoneIcons.NotChosen })]) { IsMenu = true })));

    private void Switch(string title, string detail, Func<bool> read, Action<bool> set)
    {
        // The whole row is tapped; the switch only shows how it stands
        var shown = PhoneStyle.Switch(read());
        Button? row = null;
        row = PhoneStyle.Row(null, title, detail, () =>
        {
            set(read() == false);
            shown.IsChecked = read();
            Name();
        }, shown);
        Name();
        _list.Children.Add(row);

        void Name() => AutomationProperties.SetName(row!, $"{title}, {(read() ? "on" : "off")}, {detail}");
    }

    private void Volume(string name, double percent, Action<double> set)
    {
        var slider = new PhoneStyle.PlainSlider { Minimum = 0, Maximum = 100, Value = percent, MinHeight = PhoneStyle.TouchHeight, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => set(e.NewValue);
        var label = PhoneStyle.Text(name);
        label.MinWidth = 64;
        DockPanel.SetDock(label, Dock.Left);
        var line = new DockPanel { HorizontalSpacing = 16, Margin = new Thickness(16, 0) };
        line.Children.Add(label);
        line.Children.Add(slider);
        _list.Children.Add(line);
    }

    private static void OpenNotificationSettings()
    {
        if (MainActivity.Current is { } activity)
        {
            activity.StartActivity(new Intent(Android.Provider.Settings.ActionAppNotificationSettings).PutExtra(Android.Provider.Settings.ExtraAppPackage, activity.PackageName));
        }
    }
}
