using System;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Which transcript belongs to a resident. The file carries the account name (LLIMSession::buildHistoryFileName,
    /// llimview.cpp:1533-1549), since the name a chat shows changes with the display name and the name format.
    /// </summary>
    internal static class ChatLogNames
    {
        /// <summary>"first.last", or "name" for an account without a last name (LLCacheName::buildUsername, llcachename.cpp:594).</summary>
        public static string ForAccount(string fullName)
        {
            return ResidentNameMatch.AccountName(fullName).Replace(' ', '.');
        }

        /// <summary>The name to use while the account name is not known: the one in brackets, or the title as it is.</summary>
        public static string ForTitle(string title)
        {
            return BracketedName(title) is { } account ? ForAccount(account) : title;
        }

        /// <summary>
        /// Whether a transcript with this title is the resident's: older files were named "Name Resident", "First Last" or
        /// "Display Name (account)", whichever the chat showed.
        /// </summary>
        public static bool IsOf(string fileTitle, string account)
        {
            return string.Equals(Key(fileTitle), ResidentNameMatch.AccountName(account), StringComparison.Ordinal);
        }

        /// <summary>The same for every title a chat with somebody was saved under.</summary>
        public static string Key(string fileTitle)
        {
            return ResidentNameMatch.AccountName(BracketedName(fileTitle) ?? fileTitle);
        }

        private static string? BracketedName(string title)
        {
            var trimmed = title.Trim();
            var open = trimmed.LastIndexOf(" (", StringComparison.Ordinal);
            return open > 0 && trimmed.EndsWith(')') && trimmed.Length > open + 3 ? trimmed[(open + 2)..^1] : null;
        }
    }
}
