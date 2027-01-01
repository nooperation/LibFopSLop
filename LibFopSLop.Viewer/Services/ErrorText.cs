using LibFopSLop.Client;
using LibFopSLop.Client.Models;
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
                ConnectionException trouble when SignInTrouble.Describe(trouble, InternetAccess.Latest, TrueTime.Now) is { } text => text,
                // The grid agreed, and then the region did not answer or refused, five times
                ConnectionException { Stage: ConnectionStage.LoginAccepted, InnerException: GridException silence } =>
                    "The region did not let you in. Choose another place to start, such as your home, and teleport from there."
                    + (silence.HttpStatus is { } status ? $" (HTTP {status}.)" : string.Empty),
                ConnectionException { InnerException: GridException refusal } => DescribeGrid(refusal),
                ConnectionException connection =>
                    $"Could not enter the region during {Humanize(connection.Stage.ToString())} ({connection.Code}).",
                RemoteTeleportException remote => DescribeRemoteTeleport(remote),
                RegionException region => DescribeRegion(region),
                ModelUploadException model => DescribeModelUpload(model),
                AvatarSeatingException { Code: "SitConfirmationTimeout" } => "You could not sit down there. Another seat, or a click on another part of it, may work.",
                AvatarSeatingException { Code: "SitApproachInterrupted" } => "You moved before you reached the seat.",
                AvatarSeatingException { Code: { } seat } when seat.StartsWith("SitApproachAvatarParented", StringComparison.Ordinal) => "You are still on another seat. Stand up first.",
                AvatarSeatingException { Code: "SitRegionCrossingTimeout" or "SitRegionNotReady" or "SitSeatNotObservedAfterCrossing" } => "The seat is in another region, and you did not get there.",
                AvatarSeatingException => "You could not get to the seat.",
                ObjectException { Code: "ObjectNotObserved" } => "That object is not here, or has not loaded yet.",
                ObjectException { Code: "OwnedCopyableTaskAssetRequired" or "OwnedCopyableTaskNotecardRequired" } => "You may not copy this item, so its contents cannot be read in the object.",
                ObjectException { Code: "ObjectRezRefused" } => "The region does not let it stand there; its own message says why.",
                ObjectException { Code: "ObjectCannotBeFlexible" } => "Only boxes, cylinders and prisms can be flexible.",
                ObjectException { Code: "WorldRootCannotUseNoneShape" } => "Only a linked part can have no physics shape, not the root.",
                ObjectException { Code: "ObjectPhysicsShapeUnsupportedByRegion" } => "This region does not know that physics shape.",
                ObjectException { Code: { } code } when code.EndsWith("ReadbackTimeout", StringComparison.Ordinal) => "The region did not confirm the change.",
                ObjectException { Detail: { Length: > 0 } detail } objectError => $"{objectError.Code}: {detail}",
                AssetUploadException { Code: "AssetUploadTooLarge" } => "The file is too large to upload.",
                AssetUploadException { Detail: { Length: > 0 } reason } => $"The upload did not work. The grid says: {reason}",
                AssetUploadException { Code: "AssetUploadCapabilityNotGranted" } => "This region does not take uploads.",
                AssetUploadException { Code: "AssetUploadNotJpeg2000" } => "The file is not an image that can be uploaded.",
                AssetUploadException { Code: "AssetUploadEmpty" } => "The file is empty.",
                AssetUploadException => "The upload did not work. The grid did not say why.",
                MapException { Code: "MapBlockTimeout" } => "Second Life did not send this part of the map. Move the map a little to ask again.",
                GroupException { Code: "GroupJoinRefused" } => "The group did not let you in.",
                GroupException { Code: "GroupMembershipLimitReached" } => "You are in as many groups as your account allows. Leave one first.",
                GroupException { Code: "GroupJoinInsufficientFunds" } => "You do not have enough L$ to join this group.",
                GroupException { Code: "GroupJoinTimeout" } => "Second Life did not say whether you are in the group now. Look at your groups before you try again.",
                MoneyException { Code: "InsufficientFunds" } => "You do not have enough L$.",
                MoneyException { Code: "MoneyTransferFailed" } => "Second Life refused the payment. Nothing was paid.",
                MoneyException { Code: "ObjectBuyTimeout" or "ObjectBuyClosed" } => "Second Life did not say whether you bought it. Look at your balance and your inventory before you try again.",
                MoneyException { Code: { } code } when code.StartsWith("MoneyTransfer", StringComparison.Ordinal) => "Second Life did not say whether the money was paid. Look at your balance before you try again.",
                MuteListException { Code: "MuteListLimitReached" } => "The mute list is full.",
                MuteListException { Code: "MuteListLindenUnsupported" } => "Text from Linden Lab staff cannot be muted.",
                MuteListException { Code: "MuteListSelfUnsupported" } => "You cannot mute yourself.",
                MuteListException { Code: "MuteListEntryNotApplied" } => "That entry is no longer on the mute list.",
                { Message: "InventoryAssetTransferUnknownSource" } => "The grid no longer has the contents of this item.",
                { Message: "LandmarkRegionUnavailable" } => "The region of this landmark is gone.",
                OperationCanceledException => "The operation was cancelled.",
                TimeoutException => "The operation timed out.",
                UnauthorizedAccessException => "The file or folder could not be accessed.",
                IOException io => $"A file operation failed: {io.Message}",
                _ => string.IsNullOrWhiteSpace(exception.Message)
                    ? "The operation failed."
                    : IsCode(exception.Message) ? $"The operation failed: {Humanize(exception.Message)}." : exception.Message,
            };
        }

        private static string DescribeModelUpload(ModelUploadException error)
        {
            return error.Code switch
            {
                "InsufficientFunds" => "There are not enough L$ for the upload fee.",
                _ when error.Detail is { Length: > 0 } detail => error.Identifier is { Length: > 0 } identifier ? $"{detail} ({identifier})" : detail,
                _ => $"The model was refused ({error.Code}).",
            };
        }

        public static string DescribeGrid(GridException error)
        {
            if (error is { Code: GridErrorCode.LoginRejected, ServerMessage: { Length: > 0 } reason })
            {
                // The grid's own words say what to do: a wrong password, an account on hold, still being logged out
                return reason;
            }

            if (error is { Code: GridErrorCode.ProxyFailure, ServerMessage: { } fault })
            {
                return $"The SOCKS proxy cannot be used. {fault} Its settings are in Preferences, Network.";
            }

            var message = error.Code switch
            {
                GridErrorCode.InvalidCredentials => "The account name or password was not accepted.",
                GridErrorCode.InvalidStart => "The start location is not valid. Use last, home, a region name, or Region/X/Y/Z.",
                GridErrorCode.TransportFailure => "Second Life did not answer. Check the network connection.",
                GridErrorCode.MfaRequired => "This account needs the code of its authenticator app. Sign in from the sign-in form.",
                GridErrorCode.TermsRequired => "Second Life has new terms to agree to. Sign in from the sign-in form.",
                GridErrorCode.UpdateRequired => "The grid requires a newer viewer version.",
                GridErrorCode.CriticalMessageRequired => "Second Life has a message to read first. Sign in from the sign-in form.",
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
            if (error.Code == RemoteTeleportException.Cancelled)
            {
                return "Teleport cancelled.";
            }

            if (error.RefusedRating is { } rating)
            {
                return $"The region has {RegionAlertText.RatingName(rating)} content, which your content rating does not allow.";
            }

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

        /// <summary>A code of the library, such as InventoryItemNotFound, instead of a sentence.</summary>
        private static bool IsCode(string message) =>
            char.IsAsciiLetterUpper(message[0]) && message.All(char.IsAsciiLetterOrDigit) && message.Skip(1).Any(char.IsAsciiLetterUpper);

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
