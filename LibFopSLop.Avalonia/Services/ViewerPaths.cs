namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Per-install and per-account viewer storage. Account-specific logs and caches live under
    /// <c>LibFopSLop/viewer/&lt;firstname.lastname&gt;</c>; this root may move in a future release.
    /// </summary>
    public static class ViewerPaths
    {
        public static string RootDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LibFopSLop", "viewer");

        /// <summary>The pre-account-directory settings location, read once for migration.</summary>
        public static string LegacySettingsDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LibFopSLop", "Viewer");

        public static string LegacySettingsPath => Path.Combine(LegacySettingsDirectory, "settings.json");

        public static string SettingsPath => Path.Combine(RootDirectory, "settings.json");

        public static string AccountDirectory(string accountName)
        {
            return Path.Combine(RootDirectory, AccountFolderName(accountName));
        }

        public static string CacheDirectory(string accountName)
        {
            return Path.Combine(AccountDirectory(accountName), "cache");
        }

        public static string LogsDirectory(string accountName)
        {
            return Path.Combine(AccountDirectory(accountName), "logs");
        }

        /// <summary>Turns a legacy avatar name such as "First Last" into "first.last".</summary>
        public static string AccountFolderName(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
            {
                return "unknown";
            }

            var parts = accountName
                .Trim()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(Sanitize);
            var name = string.Join('.', parts);
            return name.Length == 0 ? "unknown" : name.ToLowerInvariant();
        }

        private static string Sanitize(string part)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var characters = part.ToLowerInvariant().Select(character => invalid.Contains(character) ? '_' : character).ToArray();
            return new string(characters);
        }
    }
}
