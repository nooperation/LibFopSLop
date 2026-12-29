namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Everything the viewer keeps can lie in a folder beside the program instead of in the Windows user's own folder, so that
    /// both can be carried together. The folder being there is what turns it on; where it is does not change while the viewer runs.
    /// </summary>
    public static class PortableData
    {
        public const string FolderName = "LibFopSLop-data";

        /// <summary>In the new folder until the next start, which copies the settings, chats and lists into it.</summary>
        internal const string CopyMark = "copy-at-next-start";

        /// <summary>What the viewer can fetch or make again is not copied.</summary>
        private static readonly HashSet<string> s_notCopied = new(StringComparer.OrdinalIgnoreCase)
        {
            "assets", "cache", "crash-reports", "decoded-textures-v1", "mesh-blocks", "object-cache", "sculpt-maps", "shader-cache",
        };

        private static readonly Lazy<string> s_root = new(static () => RootFor(ProgramFolder, UsualRoot));

        public static string UsualRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LibFopSLop");

        public static string ProgramFolder => AppContext.BaseDirectory;

        public static string Folder => Path.Combine(ProgramFolder, FolderName);

        /// <summary>The folder of this run, above "viewer", "assets" and "mute".</summary>
        public static string Root => s_root.Value;

        public static bool IsOn => Root == Folder;

        /// <summary>The folder is there, but only the next start uses it.</summary>
        public static bool IsPrepared => IsOn == false && Directory.Exists(Folder);

        /// <summary>How many files could not be copied at this start.</summary>
        public static int NotCopied { get; private set; }

        internal static string RootFor(string programFolder, string usual)
        {
            var folder = Path.Combine(programFolder, FolderName);
            return Directory.Exists(folder) ? folder : usual;
        }

        /// <summary>Makes the folder for the next start. Returns what went wrong, or null.</summary>
        public static string? Prepare() => Prepare(ProgramFolder);

        internal static string? Prepare(string programFolder)
        {
            // The choice of this run comes first, or the new folder would count at once
            _ = Root;
            var folder = Path.Combine(programFolder, FolderName);
            if (Directory.Exists(folder))
            {
                return null;
            }

            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, CopyMark), string.Empty);
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                try
                {
                    // Without its mark the folder would start the viewer with nothing in it
                    Directory.Delete(folder);
                }
                catch (Exception left) when (left is IOException or UnauthorizedAccessException)
                {
                }

                return exception.Message;
            }
        }

        /// <summary>The first thing a start does: copies the settings, chats and lists into a folder that was just made.</summary>
        public static void FinishCopy()
        {
            try
            {
                NotCopied = FinishCopy(UsualRoot, Folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                NotCopied = 1;
            }
        }

        internal static int FinishCopy(string from, string folder)
        {
            var mark = Path.Combine(folder, CopyMark);
            if (File.Exists(mark) == false)
            {
                return 0;
            }

            var failed = Copy(from, folder);
            File.Delete(mark);
            return failed;
        }

        private static int Copy(string from, string to)
        {
            if (Directory.Exists(from) == false)
            {
                return 0;
            }

            var failed = 0;
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from))
            {
                var name = Path.GetFileName(file);
                // The password file of the test tools stays where the tools look for it
                if (name.StartsWith("inventory-cache-", StringComparison.OrdinalIgnoreCase) || name.Equals("smoke-test.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    File.Copy(file, Path.Combine(to, name), overwrite: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }

            foreach (var inner in Directory.EnumerateDirectories(from))
            {
                var name = Path.GetFileName(inner);
                if (s_notCopied.Contains(name) == false)
                {
                    failed += Copy(inner, Path.Combine(to, name));
                }
            }

            return failed;
        }
    }
}
