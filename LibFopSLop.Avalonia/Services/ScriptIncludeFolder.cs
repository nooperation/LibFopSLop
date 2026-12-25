namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Files for #include from one folder on this computer. A script may come from anybody, and what it includes is stored
    /// with it for others to read, so nothing outside the folder is ever taken.
    /// </summary>
    public static class ScriptIncludeFolder
    {
        /// <summary>The file a script means with <paramref name="name"/>, or null when the folder has none.</summary>
        public static string? PathOf(string folder, string name)
        {
            if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || name.Contains(':'))
            {
                return null;
            }

            try
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
                var path = Path.GetFullPath(Path.Combine(root, name));
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) == false || File.Exists(path) == false)
                {
                    return null;
                }

                // A link in the folder could lead out of it
                for (FileSystemInfo? part = new FileInfo(path); part is not null && part.FullName.Length >= root.Length; part = part is FileInfo file ? file.Directory : ((DirectoryInfo)part).Parent)
                {
                    if (part.LinkTarget is not null)
                    {
                        return null;
                    }
                }

                return path;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }
}
