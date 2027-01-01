using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>The files the windows are written in, for rules that hold for all of them.</summary>
    internal static partial class WindowFiles
    {
        public static IEnumerable<string> All()
        {
            var project = Path.Combine(FindRepositoryRoot(), "LibFopSLop.Avalonia");
            return Directory.EnumerateFiles(Path.Combine(project, "Views"), "*.axaml")
                .Concat(Directory.EnumerateFiles(Path.Combine(project, "Styles"), "*.axaml"))
                .Append(Path.Combine(project, "MainWindow.axaml"));
        }

        /// <summary>The code of the windows.</summary>
        public static IEnumerable<string> AllCode()
        {
            var project = Path.Combine(FindRepositoryRoot(), "LibFopSLop.Avalonia");
            return Directory.EnumerateFiles(Path.Combine(project, "Views"), "*.cs").Concat(Directory.EnumerateFiles(project, "MainWindow*.cs"));
        }

        /// <summary>What the rows of every list and tree show.</summary>
        public static IEnumerable<(string File, string Type)> RowTypes() =>
            All().SelectMany(static file => RowTemplate().Matches(File.ReadAllText(file)).Select(match => (Path.GetFileName(file), match.Groups["type"].Value)));

        [GeneratedRegex(@"<(?<list>ListBox|TreeView)\b(?:(?!</\k<list>>).)*?<\w*DataTemplate[^>]*DataType=""(?:\w+:)?(?<type>\w+)""", RegexOptions.Singleline)]
        private static partial Regex RowTemplate();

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
