namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Says which links stop working when inventory goes to Trash; an outfit is made of links (ConfirmItemDeleteHasLinks,
    /// llinventorybridge.cpp:2237, which the official viewer only asks with inventory linking off).
    /// </summary>
    public static class LinkedItemWarning
    {
        private const int NamedFolders = 3;

        /// <param name="linkFolders">The name of the folder of every link that points to what is moved.</param>
        /// <returns>The sentence, or empty without links.</returns>
        public static string Describe(IReadOnlyCollection<string> linkFolders, bool single)
        {
            if (linkFolders.Count == 0)
            {
                return string.Empty;
            }

            var folders = linkFolders
                .Where(static name => string.IsNullOrWhiteSpace(name) == false)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var links = linkFolders.Count == 1 ? "1 link points" : $"{linkFolders.Count} links point";
            var target = single ? "it" : "them";
            var places = folders.Length == 0 ? string.Empty : $" ({string.Join(", ", folders.Take(NamedFolders))}{More(folders.Length)})";
            return $"{links} to {target}{places} and will stop working. Outfits are made of such links.";
        }

        private static string More(int folders) => folders <= NamedFolders ? string.Empty : $" and {folders - NamedFolders} more";
    }
}
