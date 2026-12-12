using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Pure parsing shared by the diagnostics script-prompt actions, so an AI agent can answer the
    /// modal script-dialog and script-permission windows by request id without clicking the UI.
    /// </summary>
    public static class ScriptPromptParsing
    {
        /// <summary>
        /// Resolves a reply button by its visible label. The index counts the hidden text-box marker,
        /// which is how the reply message addresses the buttons (and how ScriptDialogWindow counts).
        /// The marker itself is not a reply button.
        /// </summary>
        public static bool TryResolveDialogButton(
            IReadOnlyList<string> buttons,
            string label,
            out int index)
        {
            ArgumentNullException.ThrowIfNull(buttons);
            for (var candidate = 0; candidate < buttons.Count; candidate++)
            {
                if (buttons[candidate] == SimMessages.ScriptTextBoxMarker)
                {
                    continue;
                }

                if (string.Equals(buttons[candidate], label, StringComparison.Ordinal))
                {
                    index = candidate;
                    return true;
                }
            }

            index = -1;
            return false;
        }

        /// <summary>Validates an explicit reply index; the text-box marker is not a reply button.</summary>
        public static bool TryResolveDialogButtonIndex(
            IReadOnlyList<string> buttons,
            int index,
            out int resolved)
        {
            ArgumentNullException.ThrowIfNull(buttons);
            if (index >= 0
                && index < buttons.Count
                && buttons[index] != SimMessages.ScriptTextBoxMarker)
            {
                resolved = index;
                return true;
            }

            resolved = -1;
            return false;
        }

        /// <summary>
        /// Parses permission names into the official ScriptPermissions flags. Accepts the enum names
        /// case-insensitively plus the friendly aliases below, and the group words all/none/deny.
        /// </summary>
        public static bool TryParseScriptPermissions(IEnumerable<string> names, out ScriptPermissions permissions)
        {
            ArgumentNullException.ThrowIfNull(names);
            var parsed = ScriptPermissions.None;
            foreach (var raw in names)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var name = raw.Trim();
                switch (name.ToLowerInvariant())
                {
                    case "all":
                        parsed = AllPermissions;
                        continue;
                    case "none":
                    case "deny":
                        continue;
                    case "money":
                    case "debit":
                        parsed |= ScriptPermissions.DebitMoney;
                        continue;
                    case "controls":
                    case "takecontrols":
                        parsed |= ScriptPermissions.TakeControls;
                        continue;
                    case "animation":
                    case "animate":
                    case "triggeranimation":
                        parsed |= ScriptPermissions.TriggerAnimation;
                        continue;
                    case "attach":
                        parsed |= ScriptPermissions.Attach;
                        continue;
                    case "camera":
                    case "controlcamera":
                        parsed |= ScriptPermissions.ControlCamera;
                        continue;
                    case "trackcamera":
                        parsed |= ScriptPermissions.TrackCamera;
                        continue;
                    case "teleport":
                        parsed |= ScriptPermissions.Teleport;
                        continue;
                    case "overrideanimations":
                        parsed |= ScriptPermissions.OverrideAnimations;
                        continue;
                    case "forcesit":
                        parsed |= ScriptPermissions.ForceSit;
                        continue;
                    case "usegamecontrols":
                        parsed |= ScriptPermissions.UseGameControls;
                        continue;
                }

                if (Enum.TryParse<ScriptPermissions>(name, ignoreCase: true, out var value) == false
                    || Enum.IsDefined(value) == false)
                {
                    permissions = ScriptPermissions.None;
                    return false;
                }

                parsed |= value;
            }

            permissions = parsed;
            return true;
        }

        /// <summary>Every permission flag the viewer can grant (used by the "all" group word).</summary>
        public static ScriptPermissions AllPermissions { get; } =
            ScriptPermissions.DebitMoney
            | ScriptPermissions.TakeControls
            | ScriptPermissions.RemapControls
            | ScriptPermissions.TriggerAnimation
            | ScriptPermissions.Attach
            | ScriptPermissions.ReleaseOwnership
            | ScriptPermissions.ChangeLinks
            | ScriptPermissions.AddRemoveJoints
            | ScriptPermissions.ChangePermissions
            | ScriptPermissions.TrackCamera
            | ScriptPermissions.ControlCamera
            | ScriptPermissions.Teleport
            | ScriptPermissions.OverrideAnimations
            | ScriptPermissions.ForceSit
            | ScriptPermissions.UseGameControls;

        /// <summary>Renders permission flags the way the permission window and status messages do.</summary>
        public static string DescribePermissions(ScriptPermissions permissions)
        {
            if (permissions == ScriptPermissions.None)
            {
                return "no permissions";
            }

            var builder = new StringBuilder();
            foreach (var value in Enum.GetValues<ScriptPermissions>())
            {
                if (value == ScriptPermissions.None || (permissions & value) != value)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(value);
            }

            return builder.Length == 0 ? permissions.ToString() : builder.ToString();
        }
    }
}
