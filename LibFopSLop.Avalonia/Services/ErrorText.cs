using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Turns library exceptions into short, screen-reader-friendly sentences.</summary>
    public static class ErrorText
    {
        public static string Describe(Exception exception)
        {
            return exception switch
            {
                GridException grid => DescribeGrid(grid),
                ConnectionException connection =>
                    $"Could not enter the region during {Humanize(connection.Stage.ToString())} ({connection.Code}).",
                RemoteTeleportException remote => DescribeRemoteTeleport(remote),
                RegionException region => DescribeRegion(region),
                ObjectException { Detail: { Length: > 0 } detail } objectError => $"{objectError.Code}: {detail}",
                OperationCanceledException => "The operation was cancelled.",
                TimeoutException => "The operation timed out.",
                UnauthorizedAccessException => "The file or folder could not be accessed.",
                IOException io => $"A file operation failed: {io.Message}",
                _ => string.IsNullOrWhiteSpace(exception.Message)
                    ? "The operation failed."
                    : exception.Message,
            };
        }

        public static string DescribeGrid(GridException error)
        {
            var message = error.Code switch
            {
                GridErrorCode.InvalidCredentials => "The account name or password was not accepted.",
                GridErrorCode.InvalidStart => "The start location is not valid. Use last, home, a region name, or Region/X/Y/Z.",
                GridErrorCode.TransportFailure => "The login service could not be reached. Check the network connection.",
                GridErrorCode.MfaRequired => "This account requires multi-factor authentication. Complete that step in the official viewer or on the web, then try again.",
                GridErrorCode.TermsRequired => "This account must accept updated terms of service before it can sign in.",
                GridErrorCode.UpdateRequired => "The grid requires a newer viewer version.",
                GridErrorCode.CriticalMessageRequired => "The grid requires a required message to be acknowledged in the official viewer.",
                GridErrorCode.LoginRejected => "The grid rejected the login.",
                GridErrorCode.CapabilityNotGranted => "The region did not grant the capability needed for that action.",
                GridErrorCode.SeedRejected => "The region refused the capability seed.",
                _ => error.Message,
            };

            if (error.HttpStatus is { } status)
            {
                message += $" (HTTP {status}.)";
            }

            if (!string.IsNullOrWhiteSpace(error.ServerMessage))
            {
                message += $" Server said: {error.ServerMessage}";
            }

            return message;
        }

        private static string DescribeRemoteTeleport(RemoteTeleportException error)
        {
            var reason = error.Detail.Trim();
            var known = reason switch
            {
                "no_host" =>
                    "Unable to find the destination region. It may be temporarily unavailable or may no longer exist.",
                "nolandmark_tport" => "The landmark destination could not be located.",
                "noaccess_tport" => "You do not have access to that teleport destination.",
                "invalid_tport" =>
                    "Teleport attempts are limited to six per minute. Wait a minute and try again.",
                "blocked_tport" => "Teleport is currently blocked. Try again in a moment.",
                "timeout_tport" or "expired_tport" =>
                    "The teleport did not complete in time. Try again in a few minutes.",
                "invalid_region_handoff" or "expired_region_handoff" =>
                    "The region crossing did not complete. Try again in a few minutes.",
                "no_inventory_host" => "The inventory system is currently unavailable.",
                _ => null,
            };
            if (known is not null)
            {
                return known;
            }

            if (string.IsNullOrWhiteSpace(error.Detail) == false
                && string.Equals(error.Detail, error.Code, StringComparison.Ordinal) == false
                && (reason.Contains(' ') || reason.Contains('.')))
            {
                return reason;
            }

            if (string.IsNullOrWhiteSpace(error.AlertId) == false)
            {
                return $"The destination region did not accept the teleport ({error.AlertId}).";
            }

            return "The teleport failed. The destination region may be unavailable.";
        }

        private static string DescribeRegion(RegionException error)
        {
            return error.Code switch
            {
                "RegionHandleTimeout" =>
                    "The landmark's region did not respond. The landmark may point to a place that no longer exists.",
                _ => $"The region request failed ({error.Code}).",
            };
        }

        private static string Humanize(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length + 8);
            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (index > 0 && char.IsUpper(character) && !char.IsUpper(value[index - 1]))
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(character));
            }

            return builder.ToString();
        }
    }
}
