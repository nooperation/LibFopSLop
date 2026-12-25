using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record RecentPersonRow(RecentPerson Person, string Detail)
    {
        public string AccessibleName => $"{Person.Name}, {Detail}";
    }

    /// <summary>The official viewer's Recent people tab: who spoke or was written to since signing in, newest first.</summary>
    public partial class RecentPeopleWindow : Window
    {
        private readonly MainViewModel? _owner;

        public RecentPeopleWindow()
        {
            InitializeComponent();
        }

        public RecentPeopleWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            PeopleList.SelectionChanged += (_, _) => UpdateButtons();
            var timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => Fill());
            Opened += (_, _) =>
            {
                Fill();
                timer.Start();
            };
            Closed += (_, _) => timer.Stop();
        }

        private RecentPersonRow? Selected => PeopleList.SelectedItem as RecentPersonRow;

        private void Fill()
        {
            if (_owner is null)
            {
                return;
            }

            var now = DateTimeOffset.Now;
            var rows = _owner.ListRecentPeople().Select(person => new RecentPersonRow(person, person.Describe(now))).ToArray();
            if (PeopleList.ItemsSource is IEnumerable<RecentPersonRow> shown && shown.SequenceEqual(rows))
            {
                return;
            }

            var selected = Selected?.Person.AgentId;
            PeopleList.ItemsSource = rows;
            PeopleList.SelectedItem = rows.FirstOrDefault(row => row.Person.AgentId == selected);
            StatusText.Text = rows.Length == 0
                ? "Nobody yet. People appear here when they speak or you write to them."
                : "Who spoke or was written to since you signed in.";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            ProfileButton.IsEnabled = Selected is not null;
            MessageButton.IsEnabled = Selected is { } row && _owner?.RlvAllowsConversation(row.Person.AgentId) == true;
        }

        private void OnMessageClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && MessageButton.IsEnabled)
            {
                _owner?.OpenDirectMessage(row.Person.AgentId, row.Person.Name);
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                _owner?.RequestResidentProfile(row.Person.AgentId, row.Person.Name);
            }
        }

        private void OnPeopleContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is { } owner && (e.Source as global::Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is RecentPersonRow row)
            {
                ResidentMenu.Build(owner, this, row.Person.AgentId, row.Person.Name).Open(PeopleList);
                e.Handled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
