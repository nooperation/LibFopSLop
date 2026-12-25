using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record BumpRow(Guid Perpetrator, string Name, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>
    /// Bumps, pushes and hits (<c>LLFloaterBump</c>): one row per resident and collision type, newest first, with
    /// the resident menu on each row; "None detected" when the list is empty. Rows without a resolved name are
    /// held back (<c>LLFloaterBump::add</c>). Opens without taking focus so the render pump keeps running, and
    /// rebuilds at most once a second, only when the list's revision changed.
    /// </summary>
    public partial class BumpsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private long _shownRevision = -1;

        public BumpsWindow()
        {
            InitializeComponent();
        }

        public BumpsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _timer.Tick += (_, _) => Refresh();
            EntryList.ContextRequested += OnEntryContextRequested;
            Closed += (_, _) => _timer.Stop();
            Refresh();
            _timer.Start();
        }

        /// <summary>The rows currently listed (diagnostics).</summary>
        public IReadOnlyList<string> ShownRows => (EntryList.ItemsSource as IEnumerable<BumpRow>)?.Select(row => row.Text).ToArray() ?? [];

        private void Refresh()
        {
            if (_owner is null || _owner.Collisions.Revision == _shownRevision)
            {
                return;
            }

            _shownRevision = _owner.Collisions.Revision;
            var rows = new List<BumpRow>(_owner.Collisions.Count);
            foreach (var entry in _owner.Collisions.Entries)
            {
                if (entry.Name.Length == 0 || CollisionHistory.Describe(entry) is not { } text)
                {
                    continue;
                }

                rows.Add(new BumpRow(entry.Perpetrator, entry.Name, text));
            }

            if (rows.Count == 0)
            {
                rows.Add(new BumpRow(Guid.Empty, string.Empty, "None detected"));
            }

            EntryList.ItemsSource = rows;
        }

        private void OnEntryContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is null || EntryList.SelectedItem is not BumpRow { Perpetrator: var id, Name: var name } || id == Guid.Empty)
            {
                return;
            }

            ResidentMenu.Build(_owner, this, id, name).Open(EntryList);
            e.Handled = true;
        }

        private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_owner is not null && EntryList.SelectedItem is BumpRow { Perpetrator: var id, Name: var name } && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, name);
            }
        }

        private void OnClearClick(object? sender, RoutedEventArgs e)
        {
            _owner?.Collisions.Clear();
            Refresh();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
