using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Spoken and visible labels for script permission bits.</summary>
    public static class ScriptPermissionText
    {
        /// <summary>
        /// Whether an object that is not the user's own is called like the user. Whoever made it chose that, and it reads as if
        /// the request came from the user.
        /// </summary>
        /// <param name="ownNames">The user's names: display name, user name.</param>
        public static bool BearsOwnName(string objectName, string ownerName, params string[] ownNames)
        {
            return IsOneOf(objectName, ownNames) && IsOneOf(ownerName, ownNames) == false;
        }

        /// <summary>"first.last" and "first Resident" are other ways to write "First Last" and "first".</summary>
        public static bool IsOneOf(string name, params string[] names)
        {
            var wanted = Plain(name);
            return wanted.Length > 0 && names.Any(candidate => Plain(candidate) == wanted);

            static string Plain(string text)
            {
                var plain = text.Trim().Replace('.', ' ').ToLowerInvariant();
                return plain.EndsWith(" resident", StringComparison.Ordinal) ? plain[..^" resident".Length] : plain;
            }
        }

        public static IEnumerable<(ScriptPermissions Permission, string Label, string Description)> Enumerate(ScriptPermissions permissions)
        {
            foreach (var value in Enum.GetValues<ScriptPermissions>())
            {
                if (value == ScriptPermissions.None || (permissions & value) != value)
                {
                    continue;
                }

                yield return (value, Label(value), Description(value));
            }
        }

        public static string Describe(ScriptPermissions permissions)
        {
            var parts = Enumerate(permissions).Select(item => item.Label).ToArray();
            return parts.Length == 0 ? "no permissions" : string.Join(", ", parts);
        }

        public static string Label(ScriptPermissions permission)
        {
            return permission switch
            {
                ScriptPermissions.DebitMoney => "Take money from you",
                ScriptPermissions.TakeControls => "Take your movement controls",
                ScriptPermissions.RemapControls => "Remap your movement controls",
                ScriptPermissions.TriggerAnimation => "Play animations on your avatar",
                ScriptPermissions.Attach => "Attach or detach items",
                ScriptPermissions.ReleaseOwnership => "Release ownership",
                ScriptPermissions.ChangeLinks => "Change links in the object",
                ScriptPermissions.AddRemoveJoints => "Change joints",
                ScriptPermissions.ChangePermissions => "Change permissions",
                ScriptPermissions.TrackCamera => "Track your camera",
                ScriptPermissions.ControlCamera => "Control your camera",
                ScriptPermissions.Teleport => "Teleport you",
                ScriptPermissions.OverrideAnimations => "Override your animations",
                ScriptPermissions.ForceSit => "Force you to sit",
                ScriptPermissions.UseGameControls => "Use game controls",
                _ => permission.ToString(),
            };
        }

        public static string Description(ScriptPermissions permission)
        {
            return permission switch
            {
                ScriptPermissions.DebitMoney => "The script can debit Linden dollars from your account.",
                ScriptPermissions.TakeControls => "The script receives your movement input directly.",
                ScriptPermissions.RemapControls => "The script can change which keys control movement.",
                ScriptPermissions.TriggerAnimation => "The script can start animations on your avatar.",
                ScriptPermissions.Attach => "The script can attach or detach inventory on your avatar.",
                ScriptPermissions.ReleaseOwnership => "The script can release the object to its owner.",
                ScriptPermissions.ChangeLinks => "The script can link and unlink parts of the object.",
                ScriptPermissions.AddRemoveJoints => "The script can add or remove joints.",
                ScriptPermissions.ChangePermissions => "The script can change the object's permissions.",
                ScriptPermissions.TrackCamera => "The script follows your camera.",
                ScriptPermissions.ControlCamera => "The script moves your camera.",
                ScriptPermissions.Teleport => "The script can teleport your avatar.",
                ScriptPermissions.OverrideAnimations => "The script can override which animations play.",
                ScriptPermissions.ForceSit => "The script can make your avatar sit.",
                ScriptPermissions.UseGameControls => "The script can capture game control input.",
                _ => "The script requests this permission.",
            };
        }
    }
}
