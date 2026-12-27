using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>The sleep timer's menu and the notice a minute before it ends.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan s_moreMusic = TimeSpan.FromMinutes(30);

    private PendingOffer? _sleepNotice;

    private void OnSleepTimerClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || sender is not MenuItem { Tag: string tag })
        {
            return;
        }

        var minutes = int.Parse(tag, CultureInfo.InvariantCulture);
        var now = TrueTime.Now;
        var timer = minutes == 0 ? null : new SleepTimer(now.AddMinutes(minutes), model.SleepTimerSignsOut);
        model.SetSleepTimer(timer);
        model.Announcer.Announce(timer?.Describe(now) ?? "The sleep timer was stopped.", AnnouncementPriority.Polite);
    }

    private void OnSleepTimerNear(object? sender, SleepTimer timer)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        _sleepNotice = new PendingOffer(
            "SleepTimer",
            "Sleep timer",
            timer.SignsOut ? "The music stops and you are signed out in a minute" : "The music stops in a minute",
            $"The sleep timer was set for {TimedBlock.UntilText(timer.Due, TrueTime.Now)}.",
            string.Empty,
            choice =>
            {
                if (choice == OfferChoice.Accept)
                {
                    model.SetSleepTimer(new SleepTimer(TrueTime.Now + s_moreMusic, model.SleepTimerSignsOut));
                }

                return Task.CompletedTask;
            })
        {
            AcceptLabel = "30 more minutes",
            DeclineLabel = "Dismiss",
        };
        ShowOfferToast(_sleepNotice, storeWhenClosed: false);
    }

    /// <summary>The timer ended, was stopped or set anew: the notice is out of date.</summary>
    private void CloseSleepNotice()
    {
        if (_sleepNotice is { } notice)
        {
            _sleepNotice = null;
            RunInBackground(() => notice.RespondAsync(OfferChoice.Decline));
        }
    }
}
