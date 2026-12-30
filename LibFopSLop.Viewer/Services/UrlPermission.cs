using System.Globalization;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A question put to the user before anything connects to an address they did not type.</summary>
    /// <param name="Heading">The question.</param>
    /// <param name="Reason">Who wants the address opened.</param>
    /// <param name="Note">What opening it does.</param>
    /// <param name="Message">Text from the object that asks, or empty. Shown as plain text.</param>
    /// <param name="CanStopAsking">Offer to stop asking for clicked links.</param>
    public sealed record UrlPermissionRequest(
        Uri Address,
        UrlUse Use,
        LinkSafetyReport Safety,
        string Heading,
        string Reason,
        string Note,
        string Message = "",
        bool CanStopAsking = false)
    {
        private const int LongestName = 160;

        /// <summary>A name for a question's own text: no invisible or direction-changing characters, on one line, not too long.</summary>
        public static string Plain(string text)
        {
            var plain = new string(text
                .Where(character => char.GetUnicodeCategory(character) is not (UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                .ToArray()).Trim();
            return plain.Length > LongestName ? plain[..LongestName] + "..." : plain;
        }
    }

    public enum UrlPermissionChoice
    {
        Allow,
        AllowDomain,
        AllowAddress,
        Block,
        BlockDomain,
        BlockAddress,
    }

    /// <param name="Rule">The rule to remember, or null for an answer that holds once.</param>
    public sealed record UrlPermissionAnswer(bool Allowed, UrlRule? Rule, bool StopAsking)
    {
        /// <summary>The answer a button gives. Only an allowed link can stop the question.</summary>
        public static UrlPermissionAnswer Of(UrlPermissionRequest request, UrlPermissionChoice choice, bool stopAsking = false)
        {
            var allowed = choice is UrlPermissionChoice.Allow or UrlPermissionChoice.AllowDomain or UrlPermissionChoice.AllowAddress;
            var rule = choice switch
            {
                UrlPermissionChoice.AllowDomain => new UrlRule { Allow = true, Scope = UrlRuleScope.Domain, Pattern = UrlRules.AllowDomain(request.Address), Use = request.Use },
                UrlPermissionChoice.AllowAddress => new UrlRule { Allow = true, Scope = UrlRuleScope.Address, Pattern = UrlRules.AddressPattern(request.Address), Use = request.Use },
                UrlPermissionChoice.BlockDomain => new UrlRule { Scope = UrlRuleScope.Domain, Pattern = UrlRules.BlockDomain(request.Address), Use = request.Use },
                UrlPermissionChoice.BlockAddress => new UrlRule { Scope = UrlRuleScope.Address, Pattern = UrlRules.AddressPattern(request.Address), Use = request.Use },
                _ => null,
            };
            return new UrlPermissionAnswer(allowed, rule, allowed && stopAsking);
        }

        /// <summary>Keeps what is to be remembered of an answer.</summary>
        /// <param name="answer">Null when the question was left without one, which refuses once.</param>
        /// <returns>Whether the address may be opened.</returns>
        public static bool Settle(MainViewModel viewModel, UrlPermissionRequest request, UrlPermissionAnswer? answer)
        {
            if (answer?.Rule is { } rule)
            {
                viewModel.AddUrlRule(rule);
            }

            if (answer?.StopAsking == true)
            {
                viewModel.Settings.ConfirmWebLinks = false;
                viewModel.Settings.Save();
            }

            var allowed = answer?.Allowed == true;
            DiagnosticsHub.Record("url-rule", "Address question answered.", new
            {
                url = request.Address.AbsoluteUri,
                use = request.Use.ToString(),
                allowed,
                remembered = answer?.Rule?.Scope.ToString(),
            });
            return allowed;
        }
    }
}
