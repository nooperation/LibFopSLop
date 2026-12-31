using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Lines at the top that are there only while they have something to say: a teleport on its way, a silent simulator, signing in again.</summary>
internal sealed class StatusStrips : StackPanel
{
    /// <param name="voice">The bar of the voice the user is in.</param>
    public StatusStrips(MainViewModel viewModel, VoiceBar voice)
    {
        DataContext = viewModel;
        Spacing = 6;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Children.Add(Strip(nameof(MainViewModel.TeleportText), nameof(MainViewModel.IsTeleporting), "Cancel", nameof(MainViewModel.CanCancelTeleport), () => _ = viewModel.CancelTeleportAsync()));
        Children.Add(Strip(nameof(MainViewModel.TeleportRetryText), nameof(MainViewModel.IsTeleportRetryShown), "Dismiss", nameof(MainViewModel.IsTeleportRetryShown), viewModel.StopTeleportRetry));
        Children.Add(Strip(nameof(MainViewModel.ReconnectText), nameof(MainViewModel.IsReconnecting), "Stop", nameof(MainViewModel.IsReconnecting), viewModel.StopReconnecting));
        Children.Add(Strip(nameof(MainViewModel.ConnectionSilenceText), nameof(MainViewModel.IsConnectionSilent)));
        Children.Add(voice);
    }

    private static Border Strip(string text, string isShown, string action = "", string canAct = "", Action? act = null)
    {
        var content = new DockPanel { HorizontalSpacing = 8 };
        if (act is not null)
        {
            var button = PhoneStyle.Button(action, act);
            button.HorizontalAlignment = HorizontalAlignment.Right;
            button.Bind(IsVisibleProperty, new Binding(canAct));
            DockPanel.SetDock(button, Dock.Right);
            content.Children.Add(button);
        }

        var line = PhoneStyle.Text(brush: PhoneStyle.Dark.Ink, size: 14);
        line.Bind(TextBlock.TextProperty, new Binding(text));
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        content.Children.Add(line);
        var strip = new Border { Background = PhoneStyle.Strip, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 6), Child = content };
        strip.Bind(IsVisibleProperty, new Binding(isShown));
        return strip;
    }
}
