using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// A screen reader reads a row's automation name, else the text of its object. Without either it reads the type name or, for
    /// a record, every field with its ids.
    /// </summary>
    public sealed partial class SpokenRowTests
    {
        [GeneratedRegex(@"<ListBox(\s[^>]*)?>(?<body>.*?)</ListBox>", RegexOptions.Singleline)]
        private static partial Regex List();

        [GeneratedRegex(@"<DataTemplate[^>]*DataType=""(\w+:)?(?<type>\w+)""")]
        private static partial Regex RowType();

        [GeneratedRegex(@"Selector=""ListBoxItem""[^/]*?>(\s*<Setter [^>]*/>)*\s*<Setter Property=""AutomationProperties\.Name""")]
        private static partial Regex NamedByStyle();

        [GeneratedRegex(@"^<ListBox[^>]*Classes=""[^""]*(roster|condensed)")]
        private static partial Regex ThemedList();

        [Fact]
        public void EveryRowSaysWhatItShows()
        {
            var types = typeof(App).Assembly.GetTypes().Concat(typeof(ViewModels.MainViewModel).Assembly.GetTypes()).GroupBy(static type => type.Name).ToDictionary(static group => group.Key, static group => group.First());
            var project = Path.Combine(FindRepositoryRoot(), "LibFopSLop.Avalonia");
            var files = Directory.EnumerateFiles(Path.Combine(project, "Views"), "*.axaml").Append(Path.Combine(project, "MainWindow.axaml"));
            var silent = new List<string>();
            var rows = 0;
            foreach (var file in files)
            {
                foreach (Match list in List().Matches(File.ReadAllText(file)))
                {
                    var row = RowType().Match(list.Groups["body"].Value);
                    if (row.Success && types.TryGetValue(row.Groups["type"].Value, out var type))
                    {
                        rows++;
                        if (NamedByStyle().IsMatch(list.Value) == false && Speaks(type, IsNamedByTheme(list.Value)) == false)
                        {
                            silent.Add($"{Path.GetFileName(file)}: {type.Name}");
                        }
                    }
                }
            }

            Assert.True(rows > 40, $"Only {rows} lists were found.");
            Assert.True(silent.Count == 0, "Neither AccessibleName nor ToString: " + string.Join(", ", silent.Distinct()));
        }

        /// <summary>ViewerStyles.axaml reads AccessibleName for these lists only.</summary>
        private static bool IsNamedByTheme(string list) => ThemedList().IsMatch(list);

        private static bool Speaks(Type type, bool isNamedByTheme) =>
            isNamedByTheme && type.GetProperty("AccessibleName") is not null
            || type.GetMethod(nameof(ToString), Type.EmptyTypes) is { } text
                && text.DeclaringType is { } declaring && declaring != typeof(object)
                && text.GetCustomAttribute<CompilerGeneratedAttribute>() is null;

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
