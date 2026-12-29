using System.Text.RegularExpressions;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Turns a region's alert into what is shown (attempt_standard_notification and process_alert_core, llviewermessage.cpp:5062-5410).</summary>
    public static partial class RegionAlertText
    {
        private const string AlertPrefix = "ALERT: ";
        private const string NotifyPrefix = "NOTIFY: ";

        /// <summary>The text to show, or null for an alert that is not shown.</summary>
        public static string? Read(SimulatorAlertEvent alert, bool isInGroup = false)
        {
            var text = alert.Message.Trim();
            if (alert.Information.FirstOrDefault() is { } information)
            {
                switch (information.Name)
                {
                    // Both come beside the messages about the group itself (SL-13824)
                    case "JoinGroupSuccess" or "GroupDepart":
                    // Only for the marketplace listings window
                    case "SLM_UPDATE_FOLDER":
                        return null;
                    case "JoinGroupError" when information.Parameters.GetValueOrDefault("reason") is { Length: > 0 } reason:
                        return $"Unable to join group: {reason}";
                    case "JoinGroupError" when isInGroup:
                        return "Unable to join group: you are already a member.";
                }

                if (text.Length == 0)
                {
                    text = NameText(information.Name);
                }
            }

            if (text.StartsWith(AlertPrefix, StringComparison.Ordinal))
            {
                return NameText(text[AlertPrefix.Length..]);
            }

            if (text.StartsWith(NotifyPrefix, StringComparison.Ordinal))
            {
                return NameText(text[NotifyPrefix.Length..]);
            }

            if (text.StartsWith('/'))
            {
                return text[1..];
            }

            return text.Length == 0 || (alert.Modal == false && text.Contains("Autopilot canceled", StringComparison.Ordinal)) ? null : text;
        }

        /// <summary>Words for a notification the region only names. The region sends its own text beside nearly all others.</summary>
        private static string NameText(string name) => name.Trim() switch
        {
            "NotAgeVerified" => "The location you're trying to visit is restricted to residents age 18 and over.",
            var other => WordStart().Replace(other, " ").Replace('_', ' '),
        };

        /// <summary>The rating of the place that a refusal for its rating names (`_region_access`), or null for any other alert.</summary>
        public static MaturityPreference? RefusedRating(SimulatorAlertEvent alert)
        {
            foreach (var information in alert.Information)
            {
                if (information.Name is "RegionEntryAccessBlocked" or "LandClaimAccessBlocked" or "LandBuyAccessBlocked"
                    && information.Parameters.TryGetValue("_region_access", out var access)
                    && RemoteTeleportException.ReadRating(access) is { } rating)
                {
                    return rating;
                }
            }

            return null;
        }

        public static string RatingName(MaturityPreference rating) => rating switch
        {
            MaturityPreference.Adult => "Adult",
            MaturityPreference.Mature => "Moderate",
            _ => "General",
        };

        /// <summary>Why a place with this rating is closed to the resident.</summary>
        public static string RefusalText(string place, MaturityPreference rating, MaturityPreference preferred, MaturityPreference maximum)
        {
            if (rating > maximum)
            {
                return $"{place} has {RatingName(rating)} content, which is for adults only.";
            }

            return rating > preferred
                ? $"{place} has {RatingName(rating)} content. Your preferences only allow up to {RatingName(preferred)}."
                : $"{place} did not let you in for its {RatingName(rating)} content, although your preferences allow it. Save the content rating again in Preferences > Privacy.";
        }

        [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
        private static partial Regex WordStart();
    }
}
