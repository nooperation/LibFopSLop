using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds the resident a typed name means among search results. A name that fits nobody exactly names nobody: the search
    /// also returns people whose name only begins like it, and a message or payment to one of those reaches a stranger.
    /// </summary>
    internal static class ResidentNameMatch
    {
        /// <summary>Account names are unique, so one that fits wins; a display name counts only when a single person has it.</summary>
        public static AvatarDisplayName? Find(string typed, IReadOnlyList<AvatarDisplayName> found)
        {
            var account = AccountName(typed);
            if (found.FirstOrDefault(candidate => AccountName(candidate.Username) == account) is { } byAccount)
            {
                return byAccount;
            }

            var shown = found.Where(candidate => string.Equals(candidate.DisplayName.Trim(), typed.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToArray();
            return shown is [var single] ? single : null;
        }

        /// <summary>"First Last", "first.last", "Name Resident" and "name" in one form.</summary>
        public static string AccountName(string name)
        {
            const string newcomer = " resident";
            var plain = name.Trim().Replace('.', ' ').ToLowerInvariant();
            return plain.EndsWith(newcomer, StringComparison.Ordinal) ? plain[..^newcomer.Length] : plain;
        }
    }
}
