using System.Globalization;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Says why signing in did not work when it is not the grid that refused: the network, the clock, a firewall. The official viewer has
/// one text for all of it ("Often this means that your computer's clock is set incorrectly", strings.xml ssl_connect_error).
/// </summary>
internal static class SignInTrouble
{
    private const string StatusPage = "status.secondlifegrid.net";
    private const string WifiPage = "On the Wi-Fi of a hotel, a café or a train, open any page in a web browser first and sign in there.";

    /// <summary>Null when the usual texts fit.</summary>
    public static string? Describe(ConnectionException exception, InternetState internet, DateTimeOffset now)
    {
        if (exception.InnerException is not GridException cause)
        {
            return exception.Code switch
            {
                "CircuitAckTimeout" => "The region did not answer, although the sign-in worked. Try another place to start. If no region answers, a firewall may block Second Life, as at some schools and companies: it needs outgoing UDP, ports 12000 to 29999.",
                // Seen when the attempt before was cut off: the region still waited for that one, for a minute
                "MovementConfirmationTimeout" or "RegionHandshakeTimeout" => "The region answered, but did not let you in. It may still be busy with an earlier sign-in: try again in a minute, or choose another place to start.",
                _ => null,
            };
        }

        if (exception.Stage != ConnectionStage.Authenticating)
        {
            return cause.Code == GridErrorCode.TransportFailure && cause.HttpStatus is null
                ? "The sign-in worked, but the region could not be asked. Try another place to start. If no region answers, a firewall may block Second Life: it needs outgoing TCP, ports 443, 12043, 12046 and 21002."
                : null;
        }

        if (cause.Code == GridErrorCode.HttpFailure && cause.HttpStatus is >= 500 and <= 599)
        {
            return $"The login service is not working right now (HTTP {cause.HttpStatus}). Try again later; {StatusPage} tells about maintenance and faults.";
        }

        if (cause.Code is GridErrorCode.RedirectNotSupported or GridErrorCode.InvalidLoginResponse)
        {
            return $"The login service did not give the answer a viewer expects. {WifiPage}";
        }

        if (cause.Code != GridErrorCode.TransportFailure)
        {
            return null;
        }

        if (cause.CertificateFault == CertificateFault.Date)
        {
            return $"The login service could not prove who it is at the date this computer has: {now.ToString("d MMMM yyyy, HH:mm", CultureInfo.CurrentCulture)}. If that is wrong, set the clock right and try again.";
        }

        if (internet == InternetState.NoNetwork)
        {
            return "This computer is not connected to any network.";
        }

        if (cause.CertificateFault == CertificateFault.Stranger)
        {
            return $"Somebody else answered in place of the login service, so your password was not sent. {WifiPage} It can also be a virus scanner or a company's filter that reads web traffic.";
        }

        if (internet == InternetState.NoInternet)
        {
            return $"This computer has a network, but no internet. {WifiPage}";
        }

        return cause.RequestError switch
        {
            HttpRequestError.NameResolutionError => "The address of the login service was not found. The internet connection may be down.",
            null => $"The login service did not answer in time. Try again in a few minutes; {StatusPage} tells about maintenance and faults.",
            _ => "The login service could not be reached. Check the network connection, and whether a firewall blocks the viewer.",
        };
    }
}
