using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record EmojiCell(EmojiEntry Emoji, string ShortCode)
    {
        public string Character => Emoji.Character;
    }

    public sealed record EmojiRow(string? Header, IReadOnlyList<EmojiCell> Cells)
    {
        public bool HasHeader => Header is not null;

        public bool HasCells => Cells.Count > 0;

        public override string ToString() => Header ?? "Emoji";
    }

    public sealed class EmojiGroupTab(EmojiGroup group, string label) : ObservableObject
    {
        private bool _isSelected;

        public EmojiGroup Group { get; } = group;

        public string Icon => Group.Icon;

        public string Label { get; } = label;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    /// <summary>
    /// Emoji picker (llfloateremojipicker.cpp): recently used row, group tabs from emoji_groups.xml, shortcode search with
    /// LLEmojiDictionary::searchInShortCode, a "Frequently used" section on the first tab and a hover preview. A pick
    /// inserts the emoji and closes the picker unless Shift is held (onEmojiMouseUp). Rows are fixed-width and the list
    /// virtualizes, so only visible rows are built even for the 1,400-emoji "all" tab.
    /// </summary>
    public partial class EmojiPickerWindow : Window
    {
        private const int Columns = 9;
        private static readonly EmojiRow[] s_noRows = [];
        private readonly Action<string>? _insert;
        private readonly EmojiUsageState? _usage;
        private readonly Action? _usageChanged;
        private readonly List<(EmojiEntry Emoji, string ShortCode)> _results = new(1500);
        private readonly ObservableCollection<EmojiGroupTab> _tabs = [];
        private EmojiGroupTab? _selected;
        private string? _builtFilter;

        public EmojiPickerWindow()
        {
            InitializeComponent();
        }

        public EmojiPickerWindow(Action<string> insert, EmojiUsageState usage, Action usageChanged)
            : this()
        {
            _insert = insert;
            _usage = usage;
            _usageChanged = usageChanged;
            _allTab = new EmojiGroupTab(new EmojiGroup(char.ConvertFromUtf32(0x1F50D), "all", []), "All");
            _frequentTab = new EmojiGroupTab(new EmojiGroup(char.ConvertFromUtf32(0x23F2), "frequently used", []), "Frequently used");
            foreach (var group in EmojiDictionary.Instance.Groups)
            {
                if (group.Name != "all")
                {
                    // fillGroupEmojis collects categories into a std::map, so they show in name order.
                    var ordered = group.Categories.OrderBy(index => EmojiDictionary.Instance.Categories[index], StringComparer.Ordinal).ToArray();
                    _groupTabs.Add(new EmojiGroupTab(group with { Categories = ordered }, GroupLabel(group)));
                }
            }

            GroupList.ItemsSource = _tabs;
            _selected = _allTab;
            _allTab.IsSelected = true;
            Rebuild();
            RefreshRecent();
            SearchBox.TextChanged += (_, _) =>
            {
                if (FilterPattern != _builtFilter)
                {
                    Rebuild();
                }
            };
            Opened += (_, _) => SearchBox.Focus();
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Close();
                    e.Handled = true;
                }
            };
        }

        private readonly EmojiGroupTab? _allTab;
        private readonly EmojiGroupTab? _frequentTab;
        private readonly List<EmojiGroupTab> _groupTabs = [];

        /// <summary>The shortcode filter the picker applies (':' plus the search text, as mFilterPattern).</summary>
        public string FilterPattern => string.IsNullOrWhiteSpace(SearchBox.Text) ? string.Empty : ":" + SearchBox.Text.Trim().ToLowerInvariant();

        public int ResultCount { get; private set; }

        private static string GroupLabel(EmojiGroup group)
        {
            if (group.Name.Length > 0)
            {
                return char.ToUpperInvariant(group.Name[0]) + group.Name[1..];
            }

            var names = group.Categories.Select(index => EmojiDictionary.Instance.Categories[index]);
            var text = string.Join(", ", names);
            return text.Length == 0 ? "Emoji" : char.ToUpperInvariant(text[0]) + text[1..];
        }

        private void SelectGroup(EmojiGroupTab? tab)
        {
            if (_selected is not null)
            {
                _selected.IsSelected = false;
            }

            _selected = tab;
            if (tab is not null)
            {
                tab.IsSelected = true;
            }

            Rebuild();
        }

        /// <summary>
        /// Rebuilds the tabs and rows for the current filter (LLFloaterEmojiPicker::fillEmojis): Frequently used first,
        /// then each group's categories; tabs whose categories have no match are hidden; "All" shows every section.
        /// </summary>
        private void Rebuild()
        {
            if (_allTab is null || _frequentTab is null)
            {
                return;
            }

            var dictionary = EmojiDictionary.Instance;
            var filter = FilterPattern;
            _builtFilter = filter;
            var sections = new List<(EmojiGroupTab Tab, string Header, List<EmojiCell> Cells)>(16);
            if (_usage is not null && _usage.Frequent.Count > 0)
            {
                var cells = new List<EmojiCell>(_usage.Frequent.Count);
                foreach (var (codePoint, _) in _usage.Frequent)
                {
                    if (dictionary.TryGetByCodePoint(codePoint, out var emoji) && dictionary.IsRenderable(emoji) && Matches(emoji, filter, out var code))
                    {
                        cells.Add(new EmojiCell(emoji, code));
                    }
                }

                if (cells.Count > 0)
                {
                    sections.Add((_frequentTab, "Frequently used", cells));
                }
            }

            var total = 0;
            foreach (var tab in _groupTabs)
            {
                foreach (var category in tab.Group.Categories)
                {
                    dictionary.Search([category], filter, _results);
                    if (_results.Count == 0)
                    {
                        continue;
                    }

                    var cells = new List<EmojiCell>(_results.Count);
                    foreach (var (emoji, code) in _results)
                    {
                        if (dictionary.IsRenderable(emoji))
                        {
                            cells.Add(new EmojiCell(emoji, code));
                        }
                    }

                    if (cells.Count == 0)
                    {
                        continue;
                    }

                    total += cells.Count;

                    sections.Add((tab, Capitalize(dictionary.Categories[category]), cells));
                }
            }

            _results.Clear();
            UpdateTabs(sections);
            if (_selected is null || _tabs.Contains(_selected) == false)
            {
                if (_selected is not null)
                {
                    _selected.IsSelected = false;
                }

                _selected = _allTab;
                _allTab.IsSelected = true;
            }

            var rows = new List<EmojiRow>(total / Columns + sections.Count * 2);
            foreach (var section in sections)
            {
                if (_selected == _allTab || section.Tab == _selected)
                {
                    AddSection(rows, section.Header, section.Cells);
                }
            }

            ResultCount = total;
            RowList.ItemsSource = rows;
            PreviewIcon.Text = total == 0 ? char.ConvertFromUtf32(0x1F6D1) : string.Empty;
            PreviewText.Text = total == 0 ? "No emoji match." : filter.Length > 0 ? $"{total} match{(total == 1 ? string.Empty : "es")}" : string.Empty;
            DiagnosticsHub.Record("emoji-picker", "Emoji picker rebuilt.", new { group = _selected.Label, filter, matches = total, rows = rows.Count, tabs = _tabs.Count });
        }

        private void UpdateTabs(List<(EmojiGroupTab Tab, string Header, List<EmojiCell> Cells)> sections)
        {
            var visible = new List<EmojiGroupTab>(_groupTabs.Count + 2) { _allTab! };
            foreach (var section in sections)
            {
                if (visible.Contains(section.Tab) == false)
                {
                    visible.Add(section.Tab);
                }
            }

            if (visible.SequenceEqual(_tabs))
            {
                return;
            }

            _tabs.Clear();
            foreach (var tab in visible)
            {
                _tabs.Add(tab);
            }
        }

        private static bool Matches(EmojiEntry emoji, string filter, out string shortCode)
        {
            shortCode = emoji.Name;
            if (filter.Length <= 1)
            {
                return true;
            }

            foreach (var code in emoji.ShortCodes)
            {
                if (code.Length >= filter.Length && EmojiDictionary.SearchInShortCode(code, filter, out _, out _))
                {
                    shortCode = code;
                    return true;
                }
            }

            return false;
        }

        private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

        private static void AddSection(List<EmojiRow> rows, string header, List<EmojiCell> cells)
        {
            if (cells.Count == 0)
            {
                return;
            }

            rows.Add(new EmojiRow(header, []));
            for (var start = 0; start < cells.Count; start += Columns)
            {
                rows.Add(new EmojiRow(null, cells.GetRange(start, Math.Min(Columns, cells.Count - start))));
            }
        }

        private void RefreshRecent()
        {
            if (_usage is null)
            {
                return;
            }

            var cells = new List<EmojiCell>(Columns);
            foreach (var codePoint in _usage.Recent)
            {
                if (EmojiDictionary.Instance.TryGetByCodePoint(codePoint, out var emoji) && EmojiDictionary.Instance.IsRenderable(emoji))
                {
                    cells.Add(new EmojiCell(emoji, emoji.Name));
                    if (cells.Count == Columns)
                    {
                        break;
                    }
                }
            }

            RecentList.ItemsSource = cells;
            RecentList.IsVisible = cells.Count > 0;
        }

        /// <summary>Inserts an emoji as a click would; closes unless <paramref name="keepOpen"/> (Shift).</summary>
        public void Pick(EmojiEntry emoji, bool keepOpen)
        {
            // Usage is counted when the message is sent (updateUsedEmojis), not on pick, as in the official picker.
            _insert?.Invoke(emoji.Character);
            DiagnosticsHub.Record("emoji-picker", "Emoji picked.", new { emoji.Character, emoji.Name, keepOpen });
            if (keepOpen)
            {
                RefreshRecent();
                return;
            }

            Close();
        }

        /// <summary>Sets the search text, for diagnostics.</summary>
        public void SetSearch(string text)
        {
            SearchBox.Text = text;
            EnsureCurrent();
        }

        /// <summary>Rebuilds when the search text changed but the deferred TextChanged has not run yet.</summary>
        private void EnsureCurrent()
        {
            if (FilterPattern != _builtFilter)
            {
                Rebuild();
            }
        }

        /// <summary>The first emoji the current tab and filter show.</summary>
        public EmojiEntry? FirstResult => (RowList.ItemsSource as IEnumerable<EmojiRow>)?.FirstOrDefault(row => row.HasCells)?.Cells[0].Emoji;

        private void OnEmojiClick(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { Tag: EmojiCell cell })
            {
                var shift = (e as PointerEventArgs)?.KeyModifiers.HasFlag(KeyModifiers.Shift) ?? _shiftDown;
                Pick(cell.Emoji, shift);
            }
        }

        private bool _shiftDown;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            base.OnKeyUp(e);
        }

        private void OnEmojiPointerEntered(object? sender, PointerEventArgs e)
        {
            _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (sender is Control { Tag: EmojiCell cell })
            {
                PreviewIcon.Text = cell.Character;
                PreviewText.Text = cell.ShortCode;
            }
        }

        private void OnGroupClick(object? sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton { Tag: EmojiGroupTab tab })
            {
                SelectGroup(tab);
            }
        }

        private void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            EnsureCurrent();
            if (e.Key == Key.Enter && FirstResult is { } first)
            {
                Pick(first, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
        }
    }
}
