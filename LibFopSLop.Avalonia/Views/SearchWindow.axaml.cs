using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class SearchWindow : Window
    {
        private readonly MainViewModel? _owner;

        public SearchWindow()
        {
            InitializeComponent();
        }

        public SearchWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            var viewModel = new SearchViewModel(owner);
            DataContext = viewModel;
            viewModel.PlaceRequested += ShowPlace;
            Closed += (_, _) => viewModel.Detach();
        }

        /// <summary>Runs a search, for <c>secondlife:///app/search/&lt;category&gt;/&lt;term&gt;</c> links.</summary>
        public void StartSearch(SearchCategory category, string query)
        {
            if (DataContext is not SearchViewModel viewModel)
            {
                return;
            }

            viewModel.CategoryIndex = (int)category;
            viewModel.Query = query;
            if (query.Length > 0 && viewModel.SearchCommand.CanExecute(null) == true)
            {
                viewModel.SearchCommand.Execute(null);
            }
        }

        private void OnResultContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is null || (RowOf(e.Source) ?? ResultsList.SelectedItem as SearchResultRow) is not { } row)
            {
                return;
            }

            BuildResultMenu(row)?.Open(ResultsList);
            e.Handled = true;
        }

        private static SearchResultRow? RowOf(object? source)
        {
            return (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as SearchResultRow;
        }

        private ContextMenu? BuildResultMenu(SearchResultRow row)
        {
            if (_owner is not { } owner || DataContext is not SearchViewModel viewModel)
            {
                return null;
            }

            if (row.AgentId != Guid.Empty)
            {
                return ResidentMenu.Build(owner, this, row.AgentId, row.Title);
            }

            if (row.Payload is DirectoryGroup found)
            {
                return GroupMenu.Build(owner, this, found.GroupId, row.Title);
            }

            var menu = new ContextMenu();
            Add(row.Payload is DirectoryPlace ? "About this place" : row.PrimaryLabel, () => viewModel.OpenResult(row));
            switch (row.Payload)
            {
                case DirectoryPlace place:
                    Add("Teleport", () => Run(viewModel.PrimaryCommand));
                    Add("Show on the map", () => _ = viewModel.ShowOnMapAsync(row));
                    AddCopies($"secondlife:///app/parcel/{place.ParcelId:D}/about");
                    break;
                case DirectoryEvent searchEvent:
                    Add("Teleport", () => Run(viewModel.SecondaryCommand));
                    Add("Show on the map", () => _ = viewModel.ShowOnMapAsync(row));
                    if (viewModel.ShowReminderAction)
                    {
                        Add(viewModel.ReminderLabel, () => Run(viewModel.ReminderCommand));
                    }

                    AddCopies($"secondlife:///app/event/{searchEvent.EventId}/about");
                    break;
                case DirectoryClassified classified:
                    AddCopies($"secondlife:///app/classified/{classified.ClassifiedId:D}/about");
                    break;
            }

            return menu;

            void Add(string header, Action action)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }

            // Only what the row stands for now: the menu selects its row first
            void Run(System.Windows.Input.ICommand command)
            {
                viewModel.SelectedResult = row;
                command.Execute(null);
            }

            void AddCopies(string link)
            {
                menu.Items.Add(new Separator());
                Add("Copy name", () => Clipboard?.SetTextAsync(row.Title));
                Add("Copy link", () => Clipboard?.SetTextAsync(link));
            }
        }

        private void OnResultDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (RowOf(e.Source) is { } row && DataContext is SearchViewModel viewModel)
            {
                viewModel.OpenResult(row);
                e.Handled = true;
            }
        }

        private void OnResultKeyDown(object? sender, KeyEventArgs e)
        {
            // The window's default button would search again
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && ResultsList.SelectedItem is SearchResultRow row && DataContext is SearchViewModel viewModel)
            {
                viewModel.OpenResult(row);
                e.Handled = true;
            }
        }

        private void ShowPlace(DirectoryPlace place)
        {
            if (_owner is not null)
            {
                _ = RemotePlaceWindow.ShowParcelAsync(_owner, this, place.ParcelId, place.Name);
            }
        }

        private void OnRecentClick(object? sender, RoutedEventArgs e)
        {
            BuildRecentMenu().Open(RecentButton);
        }

        internal ContextMenu BuildRecentMenu()
        {
            var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
            if (DataContext is not SearchViewModel viewModel || viewModel.Recent.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "Nothing searched yet", IsEnabled = false });
                return menu;
            }

            foreach (var search in viewModel.Recent)
            {
                // As a text block, so that an underscore in the text is not an access key
                var item = new MenuItem { Header = new TextBlock { Text = $"{search.Text} ({viewModel.Categories[search.Category]})" } };
                item.Click += (_, _) => viewModel.SearchAgain(search);
                menu.Items.Add(item);
            }

            var forget = new MenuItem { Header = "Forget these searches" };
            forget.Click += (_, _) => viewModel.ForgetSearches();
            menu.Items.Add(new Separator());
            menu.Items.Add(forget);
            return menu;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
