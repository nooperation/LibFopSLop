namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What a shortcut can tell the viewer: <c>--account "First Last"</c> signs in to a saved account and <c>--place
    /// "Region/128/128/25"</c> (or home, last) says where, this time only. A password is never taken from there.
    /// </summary>
    public sealed record StartArguments(string Account, string? Place)
    {
        /// <summary>Those the viewer was started with.</summary>
        public static StartArguments? Current { get; set; }

        /// <summary>Null without an account, and when a link was given: the browser's part of that line is not the user's.</summary>
        public static StartArguments? Read(IReadOnlyList<string> arguments)
        {
            if (OutsideLinks.HasLink(arguments))
            {
                return null;
            }

            return ValueOf(arguments, "--account") is { } account ? new StartArguments(account, ValueOf(arguments, "--place")) : null;
        }

        private static string? ValueOf(IReadOnlyList<string> arguments, string name)
        {
            for (var index = 0; index + 1 < arguments.Count; index++)
            {
                if (string.Equals(arguments[index], name, StringComparison.OrdinalIgnoreCase))
                {
                    var value = arguments[index + 1].Trim();
                    return value.Length is > 0 and < 200 && value.StartsWith("--", StringComparison.Ordinal) == false && value.Any(char.IsControl) == false ? value : null;
                }
            }

            return null;
        }
    }
}
