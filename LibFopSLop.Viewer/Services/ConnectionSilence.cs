using System.Globalization;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services;

/// <summary>What to say while the simulator is not heard. The session outlives a short loss of the network, so nobody should sign in again too early.</summary>
public static class ConnectionSilence
{
    /// <summary>The simulator answers a ping every five seconds; two in a row are missing by then.</summary>
    public static readonly TimeSpan Noticeable = TimeSpan.FromSeconds(12);

    /// <summary>Empty while all is well.</summary>
    public static string Describe(TimeSpan silence)
    {
        if (silence < Noticeable)
        {
            return string.Empty;
        }

        var left = CircuitHealth.LongestSilence - silence;
        return left < TimeSpan.FromSeconds(1)
            ? "No answer from Second Life. The connection is about to end."
            : string.Create(
                CultureInfo.CurrentCulture,
                $"No answer from Second Life for {silence.TotalSeconds:0} seconds. You stay signed in if it comes back within {left.TotalSeconds:0} seconds. What you send now may be lost.");
    }
}
