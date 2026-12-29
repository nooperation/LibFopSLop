using System.Globalization;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What Save does with the typed names (<c>LLFloaterDisplayName::onSave</c>, llfloaterdisplayname.cpp).</summary>
    public enum DisplayNameSaveKind
    {
        Invalid,
        Change,
        Reset,
    }

    public readonly record struct DisplayNameSaveCheck(DisplayNameSaveKind Kind, string? Error);

    /// <summary>
    /// The rules of the official Change Display Name floater, kept free of UI so they can be tested: both boxes must
    /// match, a name equal to the username is a reset (posted as an empty name), and names are at most 31 characters.
    /// </summary>
    public static class DisplayNameForm
    {
        /// <summary>DISPLAY_NAME_MAX_LENGTH: characters, not bytes.</summary>
        public const int MaximumLength = 31;

        public const string InfoText =
            "Your display name is what other people see above your head. It is different from your login name. You can change it once a week.";

        public static DisplayNameSaveCheck Check(string? name, string? confirm, string? username)
        {
            name ??= string.Empty;
            confirm ??= string.Empty;
            if (string.Equals(name, confirm, StringComparison.Ordinal) == false)
            {
                return new(DisplayNameSaveKind.Invalid, "The display names you entered do not match. Please re-enter.");
            }

            if (string.IsNullOrEmpty(username) == false && string.Equals(name, username, StringComparison.Ordinal))
            {
                return new(DisplayNameSaveKind.Reset, null);
            }

            if (name.Trim().Length == 0)
            {
                return new(DisplayNameSaveKind.Invalid, "Enter a new display name.");
            }

            if (name.EnumerateRunes().Count() > MaximumLength)
            {
                return new(DisplayNameSaveKind.Invalid,
                    $"Sorry, that name is too long. Display names can have a maximum of {MaximumLength} characters. Please try a shorter name.");
            }

            if (name != name.Trim() || name.Any(char.IsControl))
            {
                return new(DisplayNameSaveKind.Invalid, "Display names cannot start or end with spaces or contain control characters.");
            }

            return new(DisplayNameSaveKind.Change, null);
        }

        /// <summary>True while the grid's once-a-week lock holds (<c>now &lt; mNextUpdate</c>).</summary>
        public static bool IsLockedOut(DateTimeOffset? nextUpdate, DateTimeOffset now) => nextUpdate is { } next && now < next;

        /// <summary>"You cannot change your Display Name until: July 18 12:17 PM." in local time.</summary>
        public static string LockoutText(DateTimeOffset nextUpdate)
        {
            var local = nextUpdate.ToLocalTime();
            return "You cannot change your Display Name until: "
                + local.ToString("MMMM dd hh:mm tt", CultureInfo.CurrentCulture) + ".";
        }

        /// <summary>The message the official notifications show for each outcome.</summary>
        public static string Describe(DisplayNameChangeResult result, string requestedName, DateTimeOffset? nextUpdate)
        {
            return result.Outcome switch
            {
                DisplayNameChangeOutcome.Confirmed =>
                    $"Hi {requestedName}! Just like in real life, it takes a while for everyone to learn about a new name. "
                    + "Please allow several days for your name to update in objects, scripts, search, etc.",
                DisplayNameChangeOutcome.AlreadyCurrent => "That is already your display name.",
                DisplayNameChangeOutcome.Cooldown => nextUpdate is { } next
                    ? LockoutText(next)
                    : "You cannot change your Display Name yet.",
                DisplayNameChangeOutcome.AlreadyAttempted => "A display name change was already sent this session.",
                DisplayNameChangeOutcome.NotAvailable or DisplayNameChangeOutcome.EligibilityUnknown =>
                    "Sorry, we could not set your display name. Please try again later.",
                DisplayNameChangeOutcome.Rejected when string.IsNullOrWhiteSpace(result.Reason) == false =>
                    $"Sorry, we could not set your display name: {result.Reason}",
                DisplayNameChangeOutcome.Unconfirmed =>
                    "The grid accepted the request but has not confirmed the new name yet.",
                _ => "Sorry, we could not set your display name. Please try again later.",
            };
        }
    }
}
