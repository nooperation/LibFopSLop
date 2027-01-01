using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Oneself: who and where, and the few things that are done without seeing the world.</summary>
internal sealed class YouPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly Action _openProfile;
    private readonly Action _openOutfits;
    private readonly Action _openGestures;
    private readonly Action _openThings;
    private readonly Action _openPayments;
    private readonly Action _openSettings;
    private readonly Action _signOut;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };

    public YouPanel(MainViewModel viewModel, Action openProfile, Action openOutfits, Action openGestures, Action openThings, Action openPayments, Action openSettings, Action signOut)
    {
        _viewModel = viewModel;
        _openProfile = openProfile;
        _openOutfits = openOutfits;
        _openGestures = openGestures;
        _openThings = openThings;
        _openPayments = openPayments;
        _openSettings = openSettings;
        _signOut = signOut;
        Child = PhoneStyle.PageOf("You", null, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            Fill();
            _ = viewModel.LoadSelfPictureAsync();
        };
        DetachedFromVisualTree += (_, _) => viewModel.PropertyChanged -= OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsSeated) or nameof(MainViewModel.IsDoNotDisturb) or nameof(MainViewModel.RegionSummary)
            or nameof(MainViewModel.ParcelSummaryText) or nameof(MainViewModel.BalanceText) or nameof(MainViewModel.SelfName)
            or nameof(MainViewModel.SelfPicture))
        {
            Fill();
        }
    }

    private void Fill()
    {
        _list.Children.Clear();
        var name = _viewModel.SelfName;
        var picture = PersonMenu.Picture(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", PhoneStyle.Accent, _viewModel.SelfPicture, size: 64);
        DockPanel.SetDock(picture, Dock.Left);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(PhoneStyle.Text(name, size: 18, isBold: true));
        texts.Children.Add(PhoneStyle.Text(_viewModel.BalanceText, PhoneStyle.Quiet, 14));
        var head = new DockPanel { HorizontalSpacing = 16, Margin = new Thickness(16, 8, 16, 16) };
        head.Children.Add(picture);
        head.Children.Add(texts);
        _list.Children.Add(head);
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, "Your profile", "What others see of you", _openProfile));
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Hanger, "Outfits", "Change what you wear", _openOutfits));
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Play, "Gestures", "Wave, dance, make a sound", _openGestures));
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Folder, "Your things", "Notecards, landmarks, pictures and the rest", _openThings));
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Money, "Payments", "What you paid and received", _openPayments));

        _list.Children.Add(PhoneStyle.Heading("Where you are"));
        var place = PhoneStyle.Text($"{_viewModel.RegionSummary}\n{_viewModel.ParcelSummaryText}");
        place.Margin = new Thickness(16, 4, 16, 8);
        _list.Children.Add(place);
        _list.Children.Add(_viewModel.IsSeated
            ? PhoneStyle.Row(PhoneIcons.Stand, "Stand up", "You are sitting", () => _viewModel.SitStandCommand.Execute(null))
            : PhoneStyle.Row(PhoneIcons.Sit, "Sit on the ground", string.Empty, () => _viewModel.SitStandCommand.Execute(null)));

        _list.Children.Add(PhoneStyle.Heading("App"));
        var isOn = _viewModel.IsDoNotDisturb;
        var quiet = PhoneStyle.Row(PhoneIcons.Quiet, "Do not disturb", "Silent, and people are told so", () => _ = _viewModel.ToggleDoNotDisturbAsync(), PhoneStyle.Switch(isOn));
        AutomationProperties.SetName(quiet, $"Do not disturb, {(isOn ? "on" : "off")}");
        _list.Children.Add(quiet);
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Settings, "Settings", string.Empty, _openSettings));
        _list.Children.Add(PhoneStyle.Row(PhoneIcons.SignOut, "Sign out", string.Empty, _signOut, brush: PhoneStyle.Trouble));
    }
}
