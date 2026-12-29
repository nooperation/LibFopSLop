using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What an address is opened for. An allow rule covers one use; a block rule covers them all.</summary>
    public enum UrlUse
    {
        /// <summary>A parcel's music stream, which the viewer itself connects to.</summary>
        Music,

        /// <summary>A web link the resident clicked.</summary>
        WebLink,

        /// <summary>A web page an object or the region asked to open.</summary>
        RequestedPage,
    }

    public enum UrlRuleScope
    {
        /// <summary>A host and every name under it.</summary>
        Domain,

        /// <summary>One exact address.</summary>
        Address,
    }

    public enum UrlVerdict
    {
        Ask,
        Allow,
        Block,
    }

    /// <summary>One remembered answer about an address.</summary>
    public sealed class UrlRule
    {
        public bool Allow { get; set; }

        public UrlRuleScope Scope { get; set; }

        /// <summary>The host of a domain rule or the full address of an address rule, as <see cref="UrlRules"/> writes them.</summary>
        public string Pattern { get; set; } = string.Empty;

        /// <summary>The use an allow rule covers; block rules ignore it.</summary>
        public UrlUse Use { get; set; }
    }

    /// <summary>
    /// The allow and block lists for addresses that residents, objects and parcels supply (UF1). The most specific rule
    /// decides: an exact address before a domain, a longer domain before a shorter one, and a block when two are equal.
    /// </summary>
    public static class UrlRules
    {
        public static UrlVerdict Evaluate(IEnumerable<UrlRule> rules, Uri address, UrlUse use)
        {
            ArgumentNullException.ThrowIfNull(rules);
            ArgumentNullException.ThrowIfNull(address);
            var host = LinkSafety.HostOf(address);
            var full = AddressPattern(address);
            var verdict = UrlVerdict.Ask;
            var best = 0;
            foreach (var rule in rules)
            {
                if (rule.Allow == true && rule.Use != use)
                {
                    continue;
                }

                int weight;
                if (rule.Scope == UrlRuleScope.Address)
                {
                    if (string.Equals(rule.Pattern, full, StringComparison.Ordinal) == false)
                    {
                        continue;
                    }

                    weight = int.MaxValue;
                }
                else
                {
                    if (rule.Pattern.Length == 0 || LinkSafety.IsHostUnder(host, rule.Pattern) == false)
                    {
                        continue;
                    }

                    weight = rule.Pattern.Length;
                }

                if (weight > best || (weight == best && rule.Allow == false))
                {
                    best = weight;
                    verdict = rule.Allow == true ? UrlVerdict.Allow : UrlVerdict.Block;
                }
            }

            return verdict;
        }

        /// <summary>Adds a rule and drops the ones it replaces (the same address or domain with another answer).</summary>
        public static void Add(List<UrlRule> rules, UrlRule rule)
        {
            ArgumentNullException.ThrowIfNull(rules);
            ArgumentNullException.ThrowIfNull(rule);
            rules.RemoveAll(existing => existing.Scope == rule.Scope
                && string.Equals(existing.Pattern, rule.Pattern, StringComparison.Ordinal) == true
                && (existing.Allow == false || rule.Allow == false || existing.Use == rule.Use));
            rules.Add(rule);
        }

        /// <summary>The address an address rule stores: as sent, without the "#..." part no server sees.</summary>
        public static string AddressPattern(Uri address)
        {
            ArgumentNullException.ThrowIfNull(address);
            var text = LinkSafety.TrueAddress(address);
            var fragment = text.IndexOf('#', StringComparison.Ordinal);
            return fragment < 0 ? text : text[..fragment];
        }

        /// <summary>
        /// The domain "always allow" covers: the exact host (and names under it), so trusting one stream does not trust its
        /// neighbours on a shared domain.
        /// </summary>
        public static string AllowDomain(Uri address) => LinkSafety.HostOf(address);

        /// <summary>The domain "always block" covers: the owner's whole domain, so another subdomain does not get past it.</summary>
        public static string BlockDomain(Uri address) => LinkSafety.OwnerDomain(LinkSafety.HostOf(address));

        /// <summary>
        /// Reads a rule typed by hand: an http(s) address with a path is an address rule, anything else a domain rule. Null
        /// when it is neither.
        /// </summary>
        public static UrlRule? Parse(string? text, bool allow, UrlUse use)
        {
            var value = text?.Trim() ?? string.Empty;
            if (value.StartsWith("*.", StringComparison.Ordinal) == true)
            {
                value = value[2..];
            }

            if (value.Length == 0 || value.Any(char.IsWhiteSpace) == true)
            {
                return null;
            }

            var hasScheme = value.Contains("://", StringComparison.Ordinal);
            var address = LinkSafety.ParseWebAddress(hasScheme ? value : "http://" + value);
            if (address is null)
            {
                return null;
            }

            if (hasScheme == true && address.PathAndQuery != "/")
            {
                return new UrlRule { Allow = allow, Scope = UrlRuleScope.Address, Pattern = AddressPattern(address), Use = use };
            }

            if (address.PathAndQuery != "/")
            {
                // "example.com/path" does not say which scheme it means.
                return null;
            }

            return new UrlRule { Allow = allow, Scope = UrlRuleScope.Domain, Pattern = LinkSafety.HostOf(address), Use = use };
        }

        /// <summary>Drops unusable rows from a settings file.</summary>
        public static List<UrlRule> Sanitize(List<UrlRule>? rules)
        {
            return rules is null
                ? []
                : rules.Where(rule => rule is not null && string.IsNullOrWhiteSpace(rule.Pattern) == false
                    && Enum.IsDefined(rule.Scope) == true && Enum.IsDefined(rule.Use) == true).ToList();
        }
    }
}
