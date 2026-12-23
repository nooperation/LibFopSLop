using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Removes what identifies the person or the session from crash report text, so a report can be pasted into a
    /// bug report or an assistant session as it is. One instance per report: identifiers are replaced by numbered
    /// placeholders (<c>&lt;uuid-3&gt;</c>), so two lines about the same object still read as the same object.
    /// <para>
    /// Removed: registered values (avatar name, agent and session identifiers), the home directory, the operating
    /// system user and machine names, URL paths and queries (capability URLs are secrets), IPv4 addresses, e-mail
    /// addresses and every UUID. Kept: URL hosts, ports, region names and positions, file names below the home
    /// directory.
    /// </para>
    /// </summary>
    internal sealed partial class CrashReportScrubber
    {
        private const int MinimumSensitiveLength = 3;

        private readonly List<(Regex Pattern, string Replacement)> _sensitive = [];
        private readonly Dictionary<string, int> _uuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly string? _userProfile;
        private readonly string? _userProfileForward;
        private readonly Regex? _userName;
        private readonly Regex? _machineName;

        public CrashReportScrubber(
            IEnumerable<(string Value, string Label)> sensitive,
            string? userProfile,
            string? userName,
            string? machineName)
        {
            // Longest first, so "First Last" goes before "First" can split it. Whole words only: a short first name
            // must not eat the inside of other words.
            foreach (var (value, label) in sensitive
                .Where(static item => string.IsNullOrWhiteSpace(item.Value) == false)
                .Select(static item => (Value: item.Value.Trim(), item.Label))
                .Distinct()
                .OrderByDescending(static item => item.Value.Length))
            {
                if (WholeWord(value) is { } pattern)
                {
                    _sensitive.Add((pattern, $"<{label}>"));
                }
            }

            if (string.IsNullOrWhiteSpace(userProfile) == false && userProfile.Length >= MinimumSensitiveLength)
            {
                _userProfile = userProfile.TrimEnd('\\', '/');
                _userProfileForward = _userProfile.Replace('\\', '/');
            }

            _userName = WholeWord(userName);
            _machineName = WholeWord(machineName);
        }

        /// <summary>The scrubber for this process: the given values plus the home directory, user and machine names.</summary>
        public static CrashReportScrubber ForThisMachine(IEnumerable<(string Value, string Label)> sensitive)
        {
            return new CrashReportScrubber(
                sensitive,
                Read(static () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                Read(static () => Environment.UserName),
                Read(static () => Environment.MachineName));
        }

        public string Scrub(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var result = text;
            foreach (var (pattern, replacement) in _sensitive)
            {
                result = pattern.Replace(result, replacement);
            }

            // Source paths from the build machine: keep them from the project folder down.
            result = SourcePath().Replace(result, " in $1");
            if (_userProfile is not null)
            {
                result = result.Replace(_userProfile, "~", StringComparison.OrdinalIgnoreCase);
                if (_userProfileForward != _userProfile)
                {
                    result = result.Replace(_userProfileForward!, "~", StringComparison.OrdinalIgnoreCase);
                }
            }

            result = Url().Replace(result, static match =>
            {
                var path = match.Groups["rest"].Value;
                return path.Length == 0
                    ? $"{match.Groups["scheme"].Value}://{match.Groups["host"].Value}"
                    : $"{match.Groups["scheme"].Value}://{match.Groups["host"].Value}/<redacted>";
            });
            result = Email().Replace(result, "<email>");
            result = Ipv4().Replace(result, static match =>
            {
                var value = match.Value;
                if (value.StartsWith("127.", StringComparison.Ordinal) || value == "0.0.0.0")
                {
                    return value;
                }

                foreach (var octet in value.Split('.'))
                {
                    if (int.Parse(octet, System.Globalization.CultureInfo.InvariantCulture) > 255)
                    {
                        return value;
                    }
                }

                return "<ip>";
            });
            result = Uuid().Replace(result, match =>
            {
                if (Guid.TryParse(match.Value, out var id) && id == Guid.Empty)
                {
                    return "<uuid-zero>";
                }

                if (_uuids.TryGetValue(match.Value, out var number) == false)
                {
                    number = _uuids.Count + 1;
                    _uuids[match.Value] = number;
                }

                return $"<uuid-{number}>";
            });
            if (_userName is not null)
            {
                result = _userName.Replace(result, "<user>");
            }

            if (_machineName is not null)
            {
                result = _machineName.Replace(result, "<machine>");
            }

            return result;
        }

        private static Regex? WholeWord(string? value)
        {
            return string.IsNullOrWhiteSpace(value) || value.Trim().Length < MinimumSensitiveLength
                ? null
                : new Regex($@"(?<![A-Za-z0-9_]){Regex.Escape(value.Trim())}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static string? Read(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                return null;
            }
        }

        // " in C:\...\LibFopSLop\LibFopSLop.Client\X.cs:line 5" -> " in LibFopSLop.Client\X.cs:line 5".
        [GeneratedRegex(@" in [^\r\n]*?[\\/](LibFopSLop\.[A-Za-z0-9.]+[\\/])", RegexOptions.CultureInvariant)]
        private static partial Regex SourcePath();

        [GeneratedRegex(@"(?<scheme>https?|wss?)://(?:[^\s/@""'<>]*@)?(?<host>[^\s/""'<>?#]+)(?<rest>[/?#][^\s""'<>]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex Url();

        [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+", RegexOptions.CultureInvariant)]
        private static partial Regex Email();

        // Not after "Version=" or a "v": four-part assembly and driver versions look the same.
        [GeneratedRegex(@"(?<![\d.]|[Vv]ersion[= ]|[Vv])(?:\d{1,3}\.){3}\d{1,3}(?![\d.]*\d)", RegexOptions.CultureInvariant)]
        private static partial Regex Ipv4();

        [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}(?![0-9A-Fa-f])", RegexOptions.CultureInvariant)]
        private static partial Regex Uuid();
    }
}
