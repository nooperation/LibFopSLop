using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LibFopSLop.Client
{
    /// <summary>Reasons to distrust a link, found from its text and address alone (nothing is looked up or fetched).</summary>
    [Flags]
    public enum LinkWarnings
    {
        None = 0,

        /// <summary>The link's text names one site and the link opens another.</summary>
        TextNamesAnotherSite = 1,

        /// <summary>The address has a "name@" part before its real host, which can be made to look like the host.</summary>
        NameBeforeHost = 2,

        /// <summary>The host uses letters from another alphabet that look like Latin ones.</summary>
        LookalikeLetters = 4,

        /// <summary>The host imitates a Second Life site and is not one.</summary>
        ImitatesSecondLife = 8,

        /// <summary>The address is on this computer or the local network.</summary>
        LocalNetwork = 16,

        /// <summary>The link's text holds invisible characters that change how it reads.</summary>
        HiddenCharacters = 32,

        /// <summary>A Linden Lab server, but the answer comes from a resident's script (<c>llRequestURL</c>).</summary>
        ScriptAnswers = 64,
    }

    /// <summary>What a link really opens, and whether to trust how it looks.</summary>
    /// <param name="Address">The web address the link opens, or null when it is not an http(s) link.</param>
    /// <param name="Host">The real host in ASCII form ("xn--..." for international names), or empty.</param>
    /// <param name="IsOfficial">The host belongs to Linden Lab.</param>
    /// <param name="ClaimedSite">The other site the text names, when <see cref="LinkWarnings.TextNamesAnotherSite"/> is set.</param>
    public sealed record LinkSafetyReport(
        Uri? Address,
        string Host,
        bool IsOfficial,
        LinkWarnings Warnings,
        string ClaimedSite)
    {
        public bool HasWarning => Warnings != LinkWarnings.None;

        public bool IsWeb => Address is not null;
    }

    /// <summary>
    /// Phishing checks for links. The official viewer only marks its own sites (the <c>Hand</c> icon of
    /// <c>LLUrlEntrySecondlifeURL</c>, <c>LLUrlEntrySimpleSecondlifeURL</c> and the SLurl entries,
    /// llui/llurlentry.cpp:516-576); the warnings are this viewer's own.
    /// </summary>
    public static class LinkSafety
    {
        // The host list of the official entries, plus slurl.com, which the official SLurl entry marks too.
        private static readonly string[] OfficialDomains =
        [
            "secondlife.com", "lindenlab.com", "tilia-inc.com", "secondlifegrid.net", "secondlife.io", "slurl.com",
        ];

        private static readonly string[] ImitatedNames = ["secondlife", "lindenlab"];

        // Top-level names that make "name.top" in a link's text read as a web address. Any two-letter one counts too.
        private static readonly HashSet<string> CommonTopLevels = new(StringComparer.OrdinalIgnoreCase)
        {
            "com", "net", "org", "info", "biz", "edu", "gov", "mil", "int", "app", "dev", "xyz", "online", "site", "shop",
            "store", "live", "club", "link", "click", "page", "blog", "cloud", "games", "game", "chat", "news", "media",
            "world", "website", "space", "tech", "top", "vip", "pro", "name", "mobi", "life", "art", "fun", "icu",
        };

        // Second-level names countries sell under ("co.uk"), so the owner's part is one label longer.
        private static readonly HashSet<string> CountrySecondLevels = new(StringComparer.OrdinalIgnoreCase)
        {
            "co", "com", "net", "org", "gov", "edu", "ac", "or", "ne", "go", "gob", "nom", "mil", "sch", "ltd", "plc", "me",
        };

        // Hosts where every customer gets a name of their own, so the parent is not one owner.
        private static readonly HashSet<string> SharedHosts = new(StringComparer.OrdinalIgnoreCase)
        {
            "github.io", "gitlab.io", "blogspot.com", "wordpress.com", "tumblr.com", "weebly.com", "wixsite.com",
            "herokuapp.com", "netlify.app", "vercel.app", "pages.dev", "workers.dev", "web.app", "firebaseapp.com",
            "azurewebsites.net", "cloudfront.net", "amazonaws.com", "duckdns.org", "ddns.net", "no-ip.org", "no-ip.com",
            "hopto.org", "zapto.org", "ngrok.io", "ngrok-free.app", "trycloudflare.com", "glitch.me", "repl.co",
            "000webhostapp.com", "altervista.org", "freeshoutcast.com",
        };

        // A web address inside a link's text: an optional scheme, a host, then the rest of the address.
        private static readonly Regex SiteInText = new(
            @"(?<![\p{L}\p{N}@._-])(?:(?<scheme>[a-z][a-z0-9+.-]*)://(?:[^\s/@]*@)?)?(?<host>(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]*[\p{L}\p{N}])?\.)+(?<top>[\p{L}][\p{L}\p{N}-]*))(?::\d+)?(?:[/?#]\S*)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

        /// <summary>
        /// Checks a link found in <paramref name="source"/>. <paramref name="label"/> is the text it is drawn with; it can
        /// only mislead when the writer chose it (<c>[address text]</c> links). The official parser already refuses some of
        /// those (<c>isWikiLinkCorrect</c>, llurlentry.cpp:186-243: a text with ".com" or "www.") and shows the brackets as
        /// written, so the text after such an address is checked as well.
        /// </summary>
        public static LinkSafetyReport Check(SlUrlMatch match, string label, string source)
        {
            ArgumentNullException.ThrowIfNull(match);
            ArgumentNullException.ThrowIfNull(source);
            var writerChoseText = match.Kind is SlUrlKind.HttpLabel or SlUrlKind.SlAppLabel;
            return Check(match.Url, writerChoseText ? label : RefusedLabel(match, source));
        }

        // The text of "[address text]" whose brackets the parser left as they were. A second address in brackets starts a
        // text of its own, which also keeps a long run of them from being checked over and over.
        private static string? RefusedLabel(SlUrlMatch match, string source)
        {
            if (match.IsLink == false || match.Start < 1 || source[match.Start - 1] != '['
                || match.End >= source.Length || source[match.End] is not (' ' or '\t'))
            {
                return null;
            }

            var rest = source.AsSpan(match.End);
            var close = rest.IndexOf(']');
            if (close < 0)
            {
                return null;
            }

            var next = rest[..close].IndexOf("[http", StringComparison.OrdinalIgnoreCase);
            return rest[..(next < 0 ? close : next)].Trim().ToString();
        }

        /// <summary>Checks an address, and the text shown for it when there is one.</summary>
        public static LinkSafetyReport Check(string? url, string? text = null)
        {
            var address = ParseWebAddress(url);
            var host = address is null ? string.Empty : HostOf(address);
            var warnings = address is null ? LinkWarnings.None : CheckAddress(address, host);
            var claimed = string.Empty;
            if (string.IsNullOrEmpty(text) == false && string.Equals(text, url, StringComparison.Ordinal) == false)
            {
                if (HasHiddenCharacters(text) == true)
                {
                    warnings |= LinkWarnings.HiddenCharacters;
                }

                claimed = FindClaimedSite(text, host);
                if (claimed.Length > 0)
                {
                    warnings |= LinkWarnings.TextNamesAnotherSite;
                }
            }

            var official = address is { UserInfo.Length: 0 } && IsOfficialHost(host) == true && IsScriptAddress(address, host) == false;
            return new LinkSafetyReport(address, host, official, warnings, claimed);
        }

        /// <summary>The http(s) address, or null for anything else.</summary>
        public static Uri? ParseWebAddress(string? url)
        {
            return Uri.TryCreate(DecodeHost(url), UriKind.Absolute, out var address) == true
                && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
                && address.Host.Length > 0
                ? address
                : null;
        }

        // The link parser escapes a whole address like the official one does (LLUrlEntryBase::escapeUrl), so an international
        // host arrives as "g%D0%BE...". Browsers decode it; Uri refuses it.
        private static string? DecodeHost(string? url)
        {
            var start = url?.IndexOf("://", StringComparison.Ordinal) ?? -1;
            if (url is null || start < 0)
            {
                return url;
            }

            start += 3;
            var end = url.IndexOfAny(['/', '?', '#', '\\'], start);
            end = end < 0 ? url.Length : end;
            var name = url.LastIndexOf('@', end - 1, end - start);
            start = name < 0 ? start : name + 1;
            var host = url[start..end];
            if (host.Contains('%', StringComparison.Ordinal) == false)
            {
                return url;
            }

            // A decoded separator would move the host, so such an address stays unreadable.
            var decoded = Uri.UnescapeDataString(host);
            return decoded.Any(character => char.IsControl(character) == true || "/\\?#@%[]<> ".Contains(character)) == true
                ? url
                : url[..start] + decoded + url[end..];
        }

        /// <summary>The host in lower-case ASCII form, without a trailing dot or IPv6 brackets.</summary>
        public static string HostOf(Uri address)
        {
            ArgumentNullException.ThrowIfNull(address);
            string host;
            try
            {
                host = address.IdnHost;
            }
            catch (UriFormatException)
            {
                host = address.Host;
            }

            return host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        }

        /// <summary>The address as it is really sent, with an international host in its ASCII form.</summary>
        public static string TrueAddress(Uri address)
        {
            ArgumentNullException.ThrowIfNull(address);
            var text = address.AbsoluteUri;
            var host = address.Host;
            if (host.All(char.IsAscii) == true)
            {
                return text;
            }

            var index = text.IndexOf(host, StringComparison.OrdinalIgnoreCase);
            return index < 0 ? text : text[..index] + HostOf(address) + text[(index + host.Length)..];
        }

        /// <summary>True for a Linden Lab host: one of the official domains or a name under it.</summary>
        public static bool IsOfficialHost(string host)
        {
            foreach (var domain in OfficialDomains)
            {
                if (IsHostUnder(host, domain) == true)
                {
                    return true;
                }
            }

            return false;
        }

        // Region servers hand llRequestURL and llRequestSecureURL addresses to scripts: https://simhost-....agni.secondlife.io:
        // 12043/cap/<id>, or 12046 for plain http. A resident's script answers them and sees who asks (x-remote-ip), so no
        // address on a grid's servers or an unusual port counts as an official page.
        private static bool IsScriptAddress(Uri address, string host)
        {
            var labels = host.Split('.');
            return address.IsDefaultPort == false || labels.Contains("agni") == true || labels.Contains("aditi") == true;
        }

        /// <summary>True when <paramref name="host"/> is <paramref name="domain"/> or a name under it.</summary>
        public static bool IsHostUnder(string host, string domain)
        {
            return string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) == true
                || (host.Length > domain.Length
                    && host[host.Length - domain.Length - 1] == '.'
                    && host.EndsWith(domain, StringComparison.OrdinalIgnoreCase) == true
                    && IPAddress.TryParse(host, out _) == false);
        }

        /// <summary>
        /// The part of a host its owner registered: "example.com" for "a.b.example.com", "example.co.uk", or the whole host
        /// for a numeric address and for shared hosting. A short built-in list stands in for the public suffix list, so an
        /// unusual suffix gives a longer or shorter name than its registry would.
        /// </summary>
        public static string OwnerDomain(string host)
        {
            if (IPAddress.TryParse(host, out _) == true)
            {
                return host;
            }

            var labels = host.Split('.');
            if (labels.Length <= 2)
            {
                return host;
            }

            var keep = 2;
            var lastTwo = labels[^2] + "." + labels[^1];
            if (SharedHosts.Contains(lastTwo) == true || (labels[^1].Length == 2 && CountrySecondLevels.Contains(labels[^2]) == true))
            {
                keep = 3;
            }

            return string.Join('.', labels[^keep..]);
        }

        /// <summary>True for this computer and private or link-local network addresses, judged by the written host only.</summary>
        public static bool IsLocalHost(string host)
        {
            if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) == true
                || host.EndsWith(".local", StringComparison.Ordinal) == true
                || host.EndsWith(".lan", StringComparison.Ordinal) == true
                || host.EndsWith(".internal", StringComparison.Ordinal) == true
                || host.EndsWith(".home.arpa", StringComparison.Ordinal) == true)
            {
                return true;
            }

            if (IPAddress.TryParse(host, out var ip) == false)
            {
                // A name without a dot is looked up on the local network.
                return host.Length > 0 && host.Contains('.') == false;
            }

            if (ip.IsIPv4MappedToIPv6 == true)
            {
                ip = ip.MapToIPv4();
            }

            if (IPAddress.IsLoopback(ip) == true || ip.Equals(IPAddress.Any) == true || ip.Equals(IPAddress.IPv6Any) == true)
            {
                return true;
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return ip.IsIPv6LinkLocal == true || ip.IsIPv6UniqueLocal == true || ip.IsIPv6SiteLocal == true;
            }

            var bytes = ip.GetAddressBytes();
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
        }

        /// <summary>Short sentences for the warnings, most telling first.</summary>
        public static IReadOnlyList<string> Describe(LinkSafetyReport report)
        {
            ArgumentNullException.ThrowIfNull(report);
            var lines = new List<string>();
            if (report.Warnings.HasFlag(LinkWarnings.TextNamesAnotherSite) == true)
            {
                lines.Add(report.IsWeb == true
                    ? $"The text says {report.ClaimedSite}, but this link goes to {report.Host}."
                    : $"The text says {report.ClaimedSite}, but this link does not open that site.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.ImitatesSecondLife) == true)
            {
                lines.Add($"{report.Host} is not a Second Life site, although its name looks like one.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.ScriptAnswers) == true)
            {
                lines.Add("A script in an object answers this address, not Linden Lab. Its owner can see who opens it.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.LookalikeLetters) == true)
            {
                lines.Add("The address uses letters from another alphabet that can look like ordinary ones.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.NameBeforeHost) == true)
            {
                lines.Add($"The part before the @ sign is not the site. The real site is {report.Host}.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.HiddenCharacters) == true)
            {
                lines.Add("The text of this link contains hidden characters that change how it reads.");
            }

            if (report.Warnings.HasFlag(LinkWarnings.LocalNetwork) == true)
            {
                lines.Add("This address is on your own computer or local network, not on the internet.");
            }

            return lines;
        }

        private static LinkWarnings CheckAddress(Uri address, string host)
        {
            var warnings = LinkWarnings.None;
            if (address.UserInfo.Length > 0)
            {
                warnings |= LinkWarnings.NameBeforeHost;
            }

            if (IsLocalHost(host) == true)
            {
                warnings |= LinkWarnings.LocalNetwork;
            }

            if (IsOfficialHost(host) == true)
            {
                return IsScriptAddress(address, host) == true ? warnings | LinkWarnings.ScriptAnswers : warnings;
            }

            var shown = ToUnicodeHost(host);
            if (HasLookalikeLetters(shown) == true)
            {
                warnings |= LinkWarnings.LookalikeLetters;
            }

            if (ImitatesSecondLife(shown) == true)
            {
                warnings |= LinkWarnings.ImitatesSecondLife;
            }

            return warnings;
        }

        private static string ToUnicodeHost(string host)
        {
            if (host.Contains("xn--", StringComparison.Ordinal) == false)
            {
                return host;
            }

            try
            {
                return new IdnMapping().GetUnicode(host);
            }
            catch (ArgumentException)
            {
                return host;
            }
        }

        // Cyrillic, Greek, Armenian or Cherokee letters under a Latin top-level name. A whole name in its own alphabet
        // ("пример.рф") is ordinary.
        private static bool HasLookalikeLetters(string host)
        {
            var labels = host.Split('.');
            if (labels[^1].All(char.IsAscii) == false)
            {
                return false;
            }

            return host.Any(character => character is (>= '\u0370' and <= '\u058F') or (>= '\u13A0' and <= '\u13FF'));
        }

        private static bool ImitatesSecondLife(string host)
        {
            var plain = Skeleton(host);
            foreach (var name in ImitatedNames)
            {
                if (plain.Contains(name, StringComparison.Ordinal) == true)
                {
                    return true;
                }
            }

            // One letter wrong, missing, added or swapped in the registered name.
            var owner = Skeleton(OwnerDomain(host).Split('.')[0]);
            return ImitatedNames.Any(name => IsOneEditAway(owner, name));
        }

        // The host with separators and accents dropped and common stand-ins replaced ("sec0nd-life" reads as secondlife).
        private static string Skeleton(string host)
        {
            var result = new StringBuilder(host.Length);
            foreach (var character in Normalized(host, NormalizationForm.FormD))
            {
                if (character is '-' or '.' || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                result.Append(char.ToLowerInvariant(character) switch
                {
                    '0' or '\u043E' or '\u03BF' or '\u0585' => 'o',
                    '1' or '|' or '\u04CF' or '\u0131' or '\u0456' or '\u03B9' => 'i',
                    '3' or '\u0435' or '\u03B5' => 'e',
                    '5' or '\u0455' => 's',
                    '\u0441' => 'c',
                    '\u0430' or '\u03B1' => 'a',
                    '\u0501' => 'd',
                    var other => other,
                });
            }

            // "l" and "i" stand in for each other, so both read as the letter the imitated names need.
            var text = result.ToString();
            return text.Replace("iife", "life", StringComparison.Ordinal).Replace("iinden", "linden", StringComparison.Ordinal);
        }

        /// <summary>True when one insertion, deletion, substitution or swap of neighbours turns one text into the other.</summary>
        private static bool IsOneEditAway(string first, string second)
        {
            if (Math.Abs(first.Length - second.Length) > 1)
            {
                return false;
            }

            var start = 0;
            while (start < first.Length && start < second.Length && first[start] == second[start])
            {
                start++;
            }

            var firstEnd = first.Length;
            var secondEnd = second.Length;
            while (firstEnd > start && secondEnd > start && first[firstEnd - 1] == second[secondEnd - 1])
            {
                firstEnd--;
                secondEnd--;
            }

            var firstLeft = firstEnd - start;
            var secondLeft = secondEnd - start;
            return (firstLeft <= 1 && secondLeft <= 1)
                || (firstLeft == 2 && secondLeft == 2 && first[start] == second[start + 1] && first[start + 1] == second[start]);
        }

        private static bool HasHiddenCharacters(string text)
        {
            return text.Any(character => character is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200E' or '\u200F' or '\u200B' or '\u2060' or '\uFEFF');
        }

        private static string FindClaimedSite(string text, string host)
        {
            var readable = Readable(text);
            var found = FindOtherSite(readable, host);
            if (found.Length > 0)
            {
                return found;
            }

            // A right-to-left override shows "moc.elgoog" as "google.com".
            if (text.Contains('\u202E') == true)
            {
                var reversed = readable.ToCharArray();
                Array.Reverse(reversed);
                return FindOtherSite(new string(reversed), host);
            }

            return string.Empty;
        }

        private static string FindOtherSite(string text, string host)
        {
            try
            {
                foreach (Match match in SiteInText.Matches(text))
                {
                    var top = match.Groups["top"].Value;
                    var isSite = match.Groups["scheme"].Success == true
                        || match.Groups["host"].Value.StartsWith("www.", StringComparison.OrdinalIgnoreCase) == true
                        || top.Length == 2
                        || CommonTopLevels.Contains(top) == true;
                    if (isSite == false)
                    {
                        continue;
                    }

                    var claimed = match.Groups["host"].Value.ToLowerInvariant();
                    if (host.Length == 0
                        || string.Equals(OwnerDomain(ToAscii(claimed)), OwnerDomain(host), StringComparison.OrdinalIgnoreCase) == false)
                    {
                        return claimed;
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // A label built to stall the check gets no benefit of the doubt.
                return "another site";
            }

            return string.Empty;
        }

        private static string ToAscii(string host)
        {
            try
            {
                return new IdnMapping().GetAscii(host);
            }
            catch (ArgumentException)
            {
                return host;
            }
        }

        // String.Normalize throws on half of a surrogate pair and on noncharacters such as U+FFFE, and a sender can write
        // either, raw or as "%EF%BF%BE".
        private static string Normalized(string text, NormalizationForm form)
        {
            var clean = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                var isNoncharacter = (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF;
                clean.Append((isNoncharacter ? Rune.ReplacementChar : rune).ToString());
            }

            return clean.ToString().Normalize(form);
        }

        // Full-width and other dots read as dots, and invisible characters are not seen at all.
        private static string Readable(string text)
        {
            var result = new StringBuilder(text.Length);
            foreach (var character in Normalized(text, NormalizationForm.FormKC))
            {
                if (character is '\u3002' or '\uFF61' or '\u2024' or '\u2027' or '\u2219' or '\u00B7')
                {
                    result.Append('.');
                }
                else if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.Format)
                {
                    result.Append(character);
                }
            }

            return result.ToString();
        }
    }
}
