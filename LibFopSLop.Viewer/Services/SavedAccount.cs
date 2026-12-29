namespace LibFopSLop.Avalonia.Services
{
    /// <summary>An account the sign-in form offers. The password is protected for the Windows user, or null when it is not kept.</summary>
    public sealed record SavedAccount(string Name, string? ProtectedPassword)
    {
        /// <summary>Whether two spellings sign in to the same account: "First Last", "first.last", and with or without "Resident".</summary>
        public static bool IsSame(string first, string second)
        {
            return string.Equals(Key(first), Key(second), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The same for every spelling, apart from upper and lower case.</summary>
        internal static string Key(string name)
        {
            const string onlyName = " resident";
            var key = string.Join(' ', name.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries));
            return key.EndsWith(onlyName, StringComparison.OrdinalIgnoreCase) ? key[..^onlyName.Length] : key;
        }
    }
}
