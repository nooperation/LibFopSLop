namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Formats a resident's name for display. Legacy names are always available immediately; display
    /// names arrive asynchronously, so every mode falls back to the legacy name until it resolves.
    /// </summary>
    public static class ViewerNameFormatter
    {
        public static string Format(
            string legacyName,
            string? username,
            string? displayName,
            ViewerNameFormat format)
        {
            var legacy = NormalizeLegacy(legacyName, username);
            if (format == ViewerNameFormat.Legacy || HasDisplayName(displayName) == false)
            {
                return legacy;
            }

            var display = displayName!.Trim();
            if (format == ViewerNameFormat.DisplayNameOnly)
            {
                return display;
            }

            // Who never chose a name has the account's as display name: once is enough (getCompleteName, llavatarname.cpp:174)
            if (IsAccountName(display, legacy, username))
            {
                return display;
            }

            var userName = UsernameForDisplay(legacy, username);
            return string.IsNullOrWhiteSpace(userName) ? display : $"{display} ({userName})";
        }

        public static string LegacyFromUsername(string? username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                return string.Empty;
            }

            var parts = username.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', parts.Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        }

        public static string UsernameFromLegacy(string? legacyName)
        {
            return string.IsNullOrWhiteSpace(legacyName)
                ? string.Empty
                : legacyName.Trim().Replace(' ', '.').ToLowerInvariant();
        }

        private static string NormalizeLegacy(string legacyName, string? username)
        {
            if (string.IsNullOrWhiteSpace(legacyName) == false && legacyName != "Resolving name…")
            {
                return legacyName.Trim();
            }

            var fromUsername = LegacyFromUsername(username);
            return fromUsername.Length == 0 ? "Resident" : fromUsername;
        }

        private static bool HasDisplayName(string? displayName)
        {
            return string.IsNullOrWhiteSpace(displayName) == false
                && displayName != "??"
                && string.Equals(displayName, "Resolving name…", StringComparison.Ordinal) == false;
        }

        private static bool IsAccountName(string display, string legacy, string? username)
        {
            const string DefaultLastName = " Resident";
            if (string.IsNullOrWhiteSpace(username) == false && ResidentNameMatch.AccountName(display) != ResidentNameMatch.AccountName(username))
            {
                // The account must never stay hidden behind a name that somebody chose
                return false;
            }

            return display == legacy
                || (legacy.EndsWith(DefaultLastName, StringComparison.Ordinal) && display == legacy[..^DefaultLastName.Length])
                || display == username?.Trim();
        }

        private static string UsernameForDisplay(string legacy, string? username)
        {
            return string.IsNullOrWhiteSpace(username)
                ? UsernameFromLegacy(legacy)
                : username.Trim();
        }
    }
}
