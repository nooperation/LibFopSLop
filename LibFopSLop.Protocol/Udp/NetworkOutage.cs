using System.Net.Sockets;

namespace LibFopSLop.Protocol.Udp;

/// <summary>
/// Pretends that this computer has lost its network for a while, for diagnostics: nothing is sent, nothing comes in and web
/// requests fail, with the error Windows gives when Wi-Fi drops. Only this process is concerned.
/// </summary>
public static class NetworkOutage
{
    private static long s_until = long.MinValue;

    private static int s_lossPercent = int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_PACKET_LOSS_PERCENT"), out var percent) ? Math.Clamp(percent, 0, 90) : 0;
    private static long s_dropped;

    /// <summary>Of a hundred packets this many are lost at random in each direction, as with poor Wi-Fi; all of them behind a firewall that blocks UDP. Web requests are not concerned.</summary>
    public static int LossPercent
    {
        get => Volatile.Read(ref s_lossPercent);
        set => Volatile.Write(ref s_lossPercent, Math.Clamp(value, 0, 100));
    }

    /// <summary>Packets lost on purpose.</summary>
    public static long Dropped => Interlocked.Read(ref s_dropped);

    internal static bool LosesThis()
    {
        var percent = LossPercent;
        if (percent == 0 || Random.Shared.Next(100) >= percent)
        {
            return false;
        }

        Interlocked.Increment(ref s_dropped);
        return true;
    }

    public static bool IsActive => Environment.TickCount64 < Volatile.Read(ref s_until);

    /// <param name="duration">Zero ends one that is under way.</param>
    public static void Begin(TimeSpan duration) => Volatile.Write(ref s_until, Environment.TickCount64 + (long)duration.TotalMilliseconds);

    internal static void ThrowIfActive()
    {
        if (IsActive)
        {
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }
    }
}
