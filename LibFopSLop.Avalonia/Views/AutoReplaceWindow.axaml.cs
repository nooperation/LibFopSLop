using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Auto-replace settings (<c>LLFloaterAutoReplaceSettings</c>, floater_autoreplace.xml): lists in priority order
    /// with import/export/new/delete/up/down, keywords of the selected list, and a keyword/replacement editor. Edits go
    /// to a copy; Save installs it, Cancel discards it, as the official floater does.
    /// </summary>
    public partial class AutoReplaceWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly AutoReplaceSettings _working = new();

        public AutoReplaceWindow()
        {
            InitializeComponent();
        }

        public AutoReplaceWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            foreach (var list in owner.AutoReplace.Lists)
            {
                _working.Lists.Add(new AutoReplaceList(list.Name, new Dictionary<string, string>(list.Replacements, StringComparer.Ordinal)));
            }

            EnabledBox.IsChecked = owner.AutoReplaceEnabled;
            RefreshLists(0);
        }

        /// <summary>The edited copy (diagnostics).</summary>
        public AutoReplaceSettings Working => _working;

        private AutoReplaceList? SelectedList =>
            ListsBox.SelectedIndex is var index && index >= 0 && index < _working.Lists.Count ? _working.Lists[index] : null;

        private void RefreshLists(int select)
        {
            ListsBox.ItemsSource = _working.Lists.Select(list => $"{list.Name} ({list.Replacements.Count})").ToList();
            ListsBox.SelectedIndex = _working.Lists.Count == 0 ? -1 : Math.Clamp(select, 0, _working.Lists.Count - 1);
            ShowWhereToMove();
            RefreshKeywords(null);
        }

        private void ShowWhereToMove()
        {
            UpButton.IsEnabled = ListsBox.SelectedIndex > 0;
            DownButton.IsEnabled = ListsBox.SelectedIndex >= 0 && ListsBox.SelectedIndex < _working.Lists.Count - 1;
        }

        private void RefreshKeywords(string? select)
        {
            var list = SelectedList;
            ListNameBox.Text = list?.Name ?? string.Empty;
            var keywords = list?.Replacements.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToList() ?? [];
            KeywordsBox.ItemsSource = keywords;
            KeywordsBox.SelectedIndex = select is null ? -1 : keywords.IndexOf(select);
            if (select is null)
            {
                KeywordBox.Text = string.Empty;
                ReplacementBox.Text = string.Empty;
            }
        }

        private void OnListSelected(object? sender, SelectionChangedEventArgs e)
        {
            ShowWhereToMove();
            if (e.AddedItems.Count > 0)
            {
                RefreshKeywords(null);
            }
        }

        private void OnKeywordSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (SelectedList is { } list && KeywordsBox.SelectedItem is string keyword && list.Replacements.TryGetValue(keyword, out var replacement))
            {
                KeywordBox.Text = keyword;
                ReplacementBox.Text = replacement;
            }
        }

        private void OnListNameKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                RenameSelected();
                e.Handled = true;
            }
        }

        private void OnListNameCommitted(object? sender, RoutedEventArgs e)
        {
            RenameSelected();
        }

        private void RenameSelected()
        {
            var name = ListNameBox.Text?.Trim() ?? string.Empty;
            if (SelectedList is not { } list || name.Length == 0 || name == list.Name)
            {
                return;
            }

            if (_working.Lists.Any(other => other.Name == name))
            {
                Status($"A list named \"{name}\" already exists.");
                ListNameBox.Text = list.Name;
                return;
            }

            list.Name = name;
            RefreshLists(ListsBox.SelectedIndex);
        }

        private void OnNewList(object? sender, RoutedEventArgs e)
        {
            var name = UniqueName("New List");
            _working.Lists.Insert(0, new AutoReplaceList(name));
            RefreshLists(0);
            ListNameBox.Focus();
            ListNameBox.SelectAll();
        }

        private string UniqueName(string baseName)
        {
            var name = baseName;
            for (var suffix = 2; _working.Lists.Any(list => list.Name == name); suffix++)
            {
                name = $"{baseName} {suffix}";
            }

            return name;
        }

        private void OnDeleteList(object? sender, RoutedEventArgs e)
        {
            var index = ListsBox.SelectedIndex;
            if (SelectedList is null)
            {
                return;
            }

            _working.Lists.RemoveAt(index);
            RefreshLists(index);
        }

        private void OnListUp(object? sender, RoutedEventArgs e)
        {
            MoveSelected(-1);
        }

        private void OnListDown(object? sender, RoutedEventArgs e)
        {
            MoveSelected(1);
        }

        private void MoveSelected(int delta)
        {
            var index = ListsBox.SelectedIndex;
            var target = index + delta;
            if (index < 0 || target < 0 || target >= _working.Lists.Count)
            {
                return;
            }

            (_working.Lists[index], _working.Lists[target]) = (_working.Lists[target], _working.Lists[index]);
            RefreshLists(target);
        }

        private void OnAddEntry(object? sender, RoutedEventArgs e)
        {
            KeywordsBox.SelectedIndex = -1;
            KeywordBox.Text = string.Empty;
            ReplacementBox.Text = string.Empty;
            KeywordBox.Focus();
        }

        private void OnDeleteEntry(object? sender, RoutedEventArgs e)
        {
            if (SelectedList is { } list && KeywordsBox.SelectedItem is string keyword && list.Replacements.Remove(keyword))
            {
                var index = KeywordsBox.SelectedIndex;
                RefreshLists(ListsBox.SelectedIndex);
                KeywordsBox.ChooseNear(index);
            }
        }

        /// <summary>Enter goes from the keyword to the replacement and then saves the entry, not the whole window.</summary>
        private void OnEntryKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || HasPendingEntry == false)
            {
                return;
            }

            e.Handled = true;
            if (ReferenceEquals(sender, KeywordBox) && string.IsNullOrEmpty(ReplacementBox.Text))
            {
                ReplacementBox.Focus();
            }
            else
            {
                SaveEntry();
            }
        }

        /// <summary>Whether the two boxes hold something that the chosen list does not have.</summary>
        private bool HasPendingEntry
        {
            get
            {
                var keyword = KeywordBox.Text?.Trim() ?? string.Empty;
                var replacement = ReplacementBox.Text ?? string.Empty;
                return (keyword.Length > 0 || replacement.Length > 0)
                    && (SelectedList is not { } list || list.Replacements.TryGetValue(keyword, out var known) == false || known != replacement);
            }
        }

        private void OnSaveEntry(object? sender, RoutedEventArgs e) => SaveEntry();

        private bool SaveEntry()
        {
            var keyword = KeywordBox.Text?.Trim() ?? string.Empty;
            var replacement = ReplacementBox.Text ?? string.Empty;
            if (SelectedList is not { } list)
            {
                Status("Select or create a list first.");
                return false;
            }

            // Official addEntryToList: a keyword is one word (no spaces) and the replacement is not empty.
            if (keyword.Length == 0 || keyword.All(AutoReplaceSettings.IsPartOfWord) == false || replacement.Length == 0)
            {
                Status("A keyword is a single word of letters, digits or underscores, and needs a replacement.");
                return false;
            }

            if (KeywordsBox.SelectedItem is string previous && previous != keyword)
            {
                list.Replacements.Remove(previous);
            }

            list.Replacements[keyword] = replacement;
            var index = ListsBox.SelectedIndex;
            RefreshLists(index);
            RefreshKeywords(keyword);
            Status($"Saved \"{keyword}\".");
            return true;
        }

        private async void OnImport(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import auto-replace list",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Auto-replace list") { Patterns = ["*.xml"] }],
            });
            if (files.Count == 0)
            {
                return;
            }

            try
            {
                await using var stream = await files[0].OpenReadAsync();
                if (AutoReplaceSettings.ParseList(stream) is not { } list)
                {
                    Status("That file is not an auto-replace list.");
                    return;
                }

                list.Name = UniqueName(list.Name);
                _working.Lists.Insert(0, list);
                RefreshLists(0);
                Status($"Imported \"{list.Name}\" ({list.Replacements.Count} entries).");
            }
            catch (Exception error) when (error is IOException or System.Xml.XmlException or UnauthorizedAccessException)
            {
                Status($"Import failed: {error.Message}");
            }
        }

        private async void OnExport(object? sender, RoutedEventArgs e)
        {
            if (SelectedList is not { } list)
            {
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export auto-replace list",
                SuggestedFileName = $"{string.Concat(list.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))}.xml",
                FileTypeChoices = [new FilePickerFileType("Auto-replace list") { Patterns = ["*.xml"] }],
            });
            if (file is null)
            {
                return;
            }

            try
            {
                await using var stream = await file.OpenWriteAsync();
                AutoReplaceSettings.ExportList(list, stream);
                Status($"Exported \"{list.Name}\".");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Status($"Export failed: {error.Message}");
            }
        }

        /// <summary>
        /// Save: install the edited lists and the enabled flag (also driven by diagnostics). An entry that was typed but not saved
        /// yet is taken as well; false when it cannot be, with the reason in the status line.
        /// </summary>
        public bool Commit()
        {
            if (_owner is null)
            {
                return true;
            }

            if (HasPendingEntry && SaveEntry() == false)
            {
                return false;
            }

            RenameSelected();
            _owner.AutoReplaceEnabled = EnabledBox.IsChecked == true;
            _owner.ApplyAutoReplace(_working);
            return true;
        }

        private void OnSave(object? sender, RoutedEventArgs e)
        {
            if (Commit())
            {
                Close();
            }
        }

        private void OnCancel(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Status(string text)
        {
            StatusText.Text = text;
        }
    }
}
