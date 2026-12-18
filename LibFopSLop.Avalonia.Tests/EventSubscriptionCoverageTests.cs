using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// Every event type the view model's dispatch switch handles must be subscribed by the session service; the
    /// pumps deliver only subscribed types, so a missing line silently disables a feature in live sessions while
    /// diagnostics injection (which calls the handler directly) keeps working.
    /// </summary>
    public sealed partial class EventSubscriptionCoverageTests
    {
        [GeneratedRegex(@"case\s+(\w+Event)\s+\w+")]
        private static partial Regex HandledEvent();

        [GeneratedRegex(@"Subscribe<(\w+Event)>\(")]
        private static partial Regex SubscribedEvent();

        [Fact]
        public void HandledClientEventsAreSubscribed()
        {
            var root = FindRepositoryRoot();
            var viewModels = Path.Combine(root, "LibFopSLop.Avalonia", "ViewModels");
            var handled = Directory.EnumerateFiles(viewModels, "MainViewModel*.cs")
                .SelectMany(file => HandledEvent().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value))
                .ToHashSet(StringComparer.Ordinal);
            var subscribed = SubscribedEvent()
                .Matches(File.ReadAllText(Path.Combine(root, "LibFopSLop.Avalonia", "Services", "SlSessionService.cs")))
                .Select(match => match.Groups[1].Value)
                .ToHashSet(StringComparer.Ordinal);
            var clientEventTypes = typeof(LibFopSLop.Client.ClientEvent).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(LibFopSLop.Client.ClientEvent)))
                .Select(type => type.Name)
                .ToHashSet(StringComparer.Ordinal);

            var missing = handled.Where(clientEventTypes.Contains).Where(name => subscribed.Contains(name) == false).Order().ToList();
            Assert.True(missing.Count == 0, "Handled but never subscribed: " + string.Join(", ", missing));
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
