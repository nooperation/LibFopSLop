using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels;

public sealed partial class MainViewModel
{
    public const string SilenceStartedText = "No answer from Second Life. Wait a moment, you are still signed in.";

    private string _connectionSilenceText = string.Empty;

    /// <summary>The strip over the chat while the simulator is not heard; empty hides it.</summary>
    public string ConnectionSilenceText
    {
        get => _connectionSilenceText;
        private set
        {
            if (SetProperty(ref _connectionSilenceText, value))
            {
                OnPropertyChanged(nameof(IsConnectionSilent));
            }
        }
    }

    public bool IsConnectionSilent => _connectionSilenceText.Length > 0;

    internal void CheckConnectionSilence()
    {
        var silence = TimeSpan.Zero;
        try
        {
            if (IsConnected && _session.Client is { } client)
            {
                silence = client.Diagnostics.GetCircuitHealth().Silence;
            }
        }
        catch (InvalidOperationException)
        {
            // Between two regions there is no circuit to ask
        }

        var wasSilent = IsConnectionSilent;
        ConnectionSilenceText = ConnectionSilence.Describe(silence);
        if (wasSilent == IsConnectionSilent)
        {
            return;
        }

        DiagnosticsHub.Record("connection-silence", IsConnectionSilent ? "The simulator is not heard." : "The silence is over.", new { seconds = silence.TotalSeconds, connected = IsConnected });
        // Once at the start and once at the end; the seconds would talk over everything else
        if (IsConnectionSilent)
        {
            Announcer.Announce(SilenceStartedText, AnnouncementPriority.Assertive);
        }
        else if (IsConnected)
        {
            RetryAfterSilence();
            Announcer.Announce("Second Life answers again.", AnnouncementPriority.Assertive);
        }
    }
}
