using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>
/// What came of something the user did, for a few seconds at the lower edge. The viewer says much more than that, all of
/// which TalkBack reads out; shown is only what goes wrong and what answers a choice.
/// </summary>
internal sealed class PhoneToast : Border
{
    private static readonly TimeSpan s_shown = TimeSpan.FromSeconds(4);
    // Long enough for the grid to answer
    private static readonly TimeSpan s_expected = TimeSpan.FromSeconds(10);

    private readonly TextBlock _text = PhoneStyle.Text(size: 14);
    private readonly DispatcherTimer _hide;
    private long? _expectedSince;

    public PhoneToast()
    {
        IsVisible = false;
        // A finger goes through to what is under it
        IsHitTestVisible = false;
        Background = PhoneStyle.Raised;
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(16, 12);
        Margin = new Thickness(16, 16, 16, 84);
        MaxWidth = 440;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        _text.MaxLines = 4;
        AutomationProperties.SetAccessibilityView(_text, AccessibilityView.Raw);
        Child = _text;
        _hide = new DispatcherTimer { Interval = s_shown };
        _hide.Tick += (_, _) => Hide();
    }

    /// <summary>The user did something whose outcome will be told.</summary>
    public void Expect() => _expectedSince = Stopwatch.GetTimestamp();

    /// <summary>What was done shows its outcome itself.</summary>
    public void Forget() => _expectedSince = null;

    public void Hear(Announcement announcement)
    {
        // Where a teleport ends is the outcome, not that it began
        if (announcement.IsChat || announcement.Text == MainViewModel.TeleportStartedText)
        {
            return;
        }

        var isAnswer = _expectedSince is { } since && Stopwatch.GetElapsedTime(since) < s_expected;
        if (announcement.Priority == AnnouncementPriority.Assertive || isAnswer)
        {
            _expectedSince = null;
            Tell(announcement.Text);
        }
    }

    public void Tell(string text)
    {
        _text.Text = text;
        IsVisible = true;
        _hide.Stop();
        _hide.Start();
        DiagnosticsHub.Record("phone-toast", text);
    }

    private void Hide()
    {
        _hide.Stop();
        IsVisible = false;
    }
}
