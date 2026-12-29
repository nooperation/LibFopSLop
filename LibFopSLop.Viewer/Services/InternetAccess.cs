using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services;

public enum InternetState
{
    Unknown,

    /// <summary>No cable, no Wi-Fi.</summary>
    NoNetwork,

    /// <summary>There is a network, but the system finds no internet behind it.</summary>
    NoInternet,
    Internet,
}

/// <summary>Whether this computer reaches the internet, as the system knows it (INetworkListManager, netlistmgr.h).</summary>
public static class InternetAccess
{
    // NLM_CONNECTIVITY_IPV4_INTERNET and NLM_CONNECTIVITY_IPV6_INTERNET
    private const int Internet = 0x40 | 0x400;
    private static InternetState s_latest;

    /// <summary>What the last <see cref="Look"/> found.</summary>
    public static InternetState Latest => s_latest;

    /// <summary>For a test: what <see cref="Look"/> finds instead of the truth.</summary>
    public static InternetState? Pretended { get; set; }

    /// <summary>Asks another process; call it off the UI thread.</summary>
    public static InternetState Look() => s_latest = Pretended ?? Find();

    private static InternetState Find()
    {
        try
        {
            if (NetworkInterface.GetIsNetworkAvailable() == false)
            {
                return InternetState.NoNetwork;
            }
        }
        catch (NetworkInformationException)
        {
            return InternetState.Unknown;
        }

        if (OperatingSystem.IsWindows() == false)
        {
            return InternetState.Unknown;
        }

        object? manager = null;
        try
        {
            manager = new NetworkListManagerComObject();
            ((INetworkListManager)manager).GetConnectivity(out var connectivity);
            return (connectivity & Internet) != 0 ? InternetState.Internet : InternetState.NoInternet;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or PlatformNotSupportedException)
        {
            return InternetState.Unknown;
        }
        finally
        {
            if (manager is not null)
            {
                Marshal.FinalReleaseComObject(manager);
            }
        }
    }

    [ComImport]
    [Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
    private class NetworkListManagerComObject
    {
    }

    /// <summary>The methods before the one that is used only hold their places.</summary>
    [ComImport]
    [Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        void GetNetworks(int flags, out IntPtr networks);

        void GetNetwork(Guid id, out IntPtr network);

        void GetNetworkConnections(out IntPtr connections);

        void GetNetworkConnection(Guid id, out IntPtr connection);

        void IsConnectedToInternet(out short isConnected);

        void IsConnected(out short isConnected);

        void GetConnectivity(out int connectivity);
    }
}
