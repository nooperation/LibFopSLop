namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>The files the windows are written in, for rules that hold for all of them.</summary>
    internal static class WindowFiles
    {
        public static IEnumerable<string> All()
        {
            var project = Path.Combine(FindRepositoryRoot(), "LibFopSLop.Avalonia");
            return Directory.EnumerateFiles(Path.Combine(project, "Views"), "*.axaml")
                .Concat(Directory.EnumerateFiles(Path.Combine(project, "Styles"), "*.axaml"))
                .Append(Path.Combine(project, "MainWindow.axaml"));
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && File.Exists(Path.Combine(directory.FullName, "LibFopSLop.slnx")) == false)
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }
}
