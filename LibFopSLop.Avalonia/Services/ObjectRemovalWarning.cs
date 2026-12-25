using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What to point out before objects are deleted or taken (LLSelectMgr::selectDelete, llselectmgr.cpp:4155;
    /// handle_take, llviewermenu.cpp:5376): locked ones, ones that cannot be copied, and ones of somebody else.
    /// </summary>
    public static class ObjectRemovalWarning
    {
        /// <param name="roots">The flags of the root of every object; null for one that is not known.</param>
        public static string ForDeleting(IReadOnlyCollection<ObjectFlags?> roots)
        {
            return Join(
                Count(roots, ObjectFlags.CanMove, "is locked", "are locked"),
                Count(roots, ObjectFlags.CanCopy, "cannot be copied, so there may be no other", "cannot be copied, so there may be no others"),
                Count(roots, ObjectFlags.OwnedByYou, "is not yours", "are not yours"));
        }

        public static string ForTaking(IReadOnlyCollection<ObjectFlags?> roots)
        {
            var foreign = Count(roots, ObjectFlags.OwnedByYou, "is not yours", "are not yours");
            return Join(
                Count(roots, ObjectFlags.CanMove, "is locked", "are locked"),
                foreign is null ? null : $"{foreign} The next owner's permissions will apply, so you may not be able to change or copy what you take.");
        }

        /// <summary>Puts the warnings, if any, above the question's own text.</summary>
        public static string Above(string warnings, string message)
        {
            return warnings.Length == 0 ? message : $"{warnings}\n\n{message}";
        }

        private static string? Count(IReadOnlyCollection<ObjectFlags?> roots, ObjectFlags right, string one, string several)
        {
            var count = roots.Count(flags => flags is { } known && known.HasFlag(right) == false);
            return count switch
            {
                0 => null,
                1 when roots.Count == 1 => $"This object {one}.",
                1 => $"1 of the {roots.Count} objects {one}.",
                _ when count == roots.Count => $"All {count} objects {several}.",
                _ => $"{count} of the {roots.Count} objects {several}.",
            };
        }

        private static string Join(params string?[] lines) => string.Join('\n', lines.Where(static line => line is not null));
    }
}
