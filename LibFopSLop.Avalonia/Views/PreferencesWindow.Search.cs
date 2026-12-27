using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Finds a setting by its words and goes to it.</summary>
    public partial class PreferencesWindow
    {
        private IReadOnlyList<PreferenceEntry>? _entries;

        /// <summary>Everything that can be set, read from the pages themselves so that a new setting is found without a list to keep.</summary>
        internal IReadOnlyList<PreferenceEntry> Entries => _entries ??= ReadEntries();

        /// <summary>Opens with this in the search box, ready to choose from what was found.</summary>
        internal void LookFor(string text)
        {
            if (text.Length == 0)
            {
                return;
            }

            SearchBox.Text = text;
            Opened += (_, _) =>
            {
                SearchBox.Focus();
                SearchBox.CaretIndex = text.Length;
            };
        }

        private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
        {
            var typed = SearchBox.Text?.Trim() ?? string.Empty;
            var found = PreferenceSearch.Find(Entries, typed);
            SearchResults.ItemsSource = found;
            SearchResults.IsVisible = found.Count > 0;
            NothingFound.IsVisible = typed.Length > 0 && found.Count == 0;
            PreferenceTabs.IsVisible = typed.Length == 0;
        }

        private void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                return;
            }

            switch (e.Key)
            {
                case Key.Escape:
                    SearchBox.Text = string.Empty;
                    e.Handled = true;
                    break;
                case Key.Enter:
                    // Never the Save button's Enter
                    e.Handled = true;
                    GoTo(SearchResults.Items.OfType<PreferenceEntry>().FirstOrDefault());
                    break;
                case Key.Down when SearchResults.ItemCount > 0:
                    SearchResults.SelectedIndex = 0;
                    SearchResults.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional);
                    e.Handled = true;
                    break;
            }
        }

        private void OnResultKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                GoTo(SearchResults.SelectedItem as PreferenceEntry);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SearchBox.Text = string.Empty;
                SearchBox.Focus();
            }
        }

        private void OnResultTapped(object? sender, TappedEventArgs e) => GoTo(SearchResults.SelectedItem as PreferenceEntry);

        private void GoTo(PreferenceEntry? entry)
        {
            if (entry?.Target is not Control target)
            {
                return;
            }

            SearchBox.Text = string.Empty;
            PreferenceTabs.SelectedItem = target.GetLogicalAncestors().OfType<TabItem>().FirstOrDefault(tab => tab.Parent == PreferenceTabs);
            foreach (var expander in target.GetLogicalAncestors().OfType<Expander>())
            {
                expander.IsExpanded = true;
            }

            DiagnosticsHub.Record("preference-search", "Went to a setting.", new { entry.Label, entry.Page });
            // The page has a size only after it was laid out
            Dispatcher.UIThread.Post(
                () =>
                {
                    target.BringIntoView();
                    target.Focus(NavigationMethod.Tab); // As if by Tab, so that the frame shows where it is
                },
                DispatcherPriority.Loaded);
        }

        private List<PreferenceEntry> ReadEntries()
        {
            var entries = new List<PreferenceEntry>();
            foreach (var tab in PreferenceTabs.Items.OfType<TabItem>())
            {
                if (tab.Content is ILogical content)
                {
                    ReadPage(content, tab.Header as string ?? string.Empty, entries);
                }
            }

            return entries;
        }

        private static void ReadPage(ILogical root, string page, List<PreferenceEntry> entries)
        {
            var heading = string.Empty;
            var first = entries.Count;
            foreach (var control in Settings(root))
            {
                if (control is TextBlock text)
                {
                    if (text.FontWeight >= global::Avalonia.Media.FontWeight.SemiBold || text.Classes.Contains("subheading"))
                    {
                        heading = text.Text ?? string.Empty;
                    }
                    else if (text.Classes.Contains("muted") && entries.Count > first)
                    {
                        // An explanation stands below what it explains
                        entries[^1] = entries[^1] with { Words = $"{entries[^1].Words} {text.Text}" };
                    }

                    continue;
                }

                var name = AutomationProperties.GetName(control) ?? string.Empty;
                var content = (control as ContentControl)?.Content as string ?? string.Empty;
                // Out of its page "Turn it on and off by itself" says little; the name for screen readers says what
                var label = name.Length > content.Length ? name : content;
                if (label.Length == 0)
                {
                    continue;
                }

                var words = new StringBuilder(heading)
                    .Append(' ').Append(name).Append(' ').Append(content)
                    .Append(' ').Append(AutomationProperties.GetHelpText(control))
                    .Append(' ').Append(ToolTip.GetTip(control) as string)
                    .Append(' ').Append((control as TextBox)?.PlaceholderText);
                entries.Add(new PreferenceEntry(label, page, words.ToString(), control));
            }
        }

        /// <summary>The settings and texts of a page in reading order, without the insides of the settings.</summary>
        private static IEnumerable<Control> Settings(ILogical parent)
        {
            foreach (var child in parent.LogicalChildren.OfType<Control>())
            {
                if (child.IsVisible == false)
                {
                    continue;
                }

                if (child is TextBlock or Button or ComboBox or TextBox or RangeBase or NumericUpDown or ListBox)
                {
                    yield return child;
                    continue;
                }

                foreach (var inner in Settings(child))
                {
                    yield return inner;
                }
            }
        }
    }
}
