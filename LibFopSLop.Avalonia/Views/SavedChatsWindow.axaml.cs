using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Reads the saved chats person by person and day by day (<see cref="ChatLogLibrary"/>), also before signing in.</summary>
    public partial class SavedChatsWindow : Window
    {
        private IReadOnlyList<SavedChat> _chats = [];
        private readonly MainViewModel? _owner;
        private int _listing;
        private int _reading;
        private string? _wantedAccount;

        public SavedChatsWindow()
        {
            InitializeComponent();
        }

        public SavedChatsWindow(IReadOnlyList<SavedChatSource> sources, SavedChatSource? chosen, MainViewModel owner)
            : this()
        {
            _owner = owner;
            AccountRow.IsVisible = sources.Count > 1;
            AccountBox.ItemsSource = sources;
            LineList.KeyDown += OnLineKeyDown;
            if (sources.Count == 0)
            {
                StatusText.Text = "Before you sign in, only the chats of accounts saved on this computer can be read here, and there is none.";
                SearchButton.IsEnabled = false;
                return;
            }

            AccountBox.SelectedItem = chosen ?? sources[0];
        }

        /// <summary>Chooses the chat with a person, once the chats are listed.</summary>
        public void ShowChatWith(string account)
        {
            _wantedAccount = account;
            FilterBox.Text = string.Empty;
            _ = ListAsync(string.Empty);
        }

        private void ChooseWanted()
        {
            if (_wantedAccount is not { } account)
            {
                return;
            }

            _wantedAccount = null;
            var chat = _chats.FirstOrDefault(chat => ChatLogNames.IsOf(chat.Name, account));
            ChatList.SelectedItem = chat;
            if (chat is null)
            {
                StatusText.Text = $"No chat with {account} is saved on this computer.";
            }
            else
            {
                ChatList.ScrollIntoView(chat);
            }

            DiagnosticsHub.Record("saved-chats", "Looked for a person.", new { found = chat is not null, days = chat?.Days.Count ?? 0 });
        }

        private SavedChatSource? Source => AccountBox.SelectedItem as SavedChatSource;

        private async void OnAccountChanged(object? sender, SelectionChangedEventArgs e) => await ListAsync(string.Empty);

        /// <param name="news">What was just done, said before the number of chats.</param>
        private async Task ListAsync(string news)
        {
            if (Source is not { } source)
            {
                return;
            }

            var listing = ++_listing;
            _chats = [];
            ShowChats();
            StatusText.Text = "Looking…";
            try
            {
                var chats = await Task.Run(() =>
                {
                    ChatLogService.Flush();
                    return ChatLogLibrary.List(source.Folder);
                });
                if (listing != _listing)
                {
                    return;
                }

                _chats = chats;
                ShowChats();
                StatusText.Text = news + (chats.Count == 0
                    ? "There are no saved chats. They are kept when \"Log conversations to disk\" is on in Preferences."
                    : $"{chats.Count} {(chats.Count == 1 ? "chat" : "chats")}. They are in {source.Folder}.");
                ChooseWanted();
                DiagnosticsHub.Record("saved-chats", "Listed.", new { chats = chats.Count, days = chats.Sum(static chat => chat.Days.Count) });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The saved chats could not be read: " + exception.Message;
            }
        }

        private void ShowChats()
        {
            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            var chosen = ChatList.SelectedItem;
            var shown = _chats.Where(chat => chat.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            ChatList.ItemsSource = shown;
            ChatList.SelectedItem = shown.Contains(chosen) ? chosen : shown.FirstOrDefault();
        }

        private void OnFilterChanged(object? sender, TextChangedEventArgs e) => ShowChats();

        private void OnChatChanged(object? sender, SelectionChangedEventArgs e)
        {
            var days = (ChatList.SelectedItem as SavedChat)?.Days ?? [];
            DeleteButton.IsEnabled = days.Count > 0;
            DayBox.ItemsSource = days;
            DayBox.SelectedIndex = days.Count > 0 ? 0 : -1;
        }

        private async void OnDayChanged(object? sender, SelectionChangedEventArgs e)
        {
            var reading = ++_reading;
            EarlierButton.IsEnabled = DayBox.SelectedIndex >= 0 && DayBox.SelectedIndex < DayBox.ItemCount - 1;
            LaterButton.IsEnabled = DayBox.SelectedIndex > 0;
            CopyButton.IsEnabled = false;
            if (DayBox.SelectedItem is not SavedChatDay day)
            {
                LineList.ItemsSource = null;
                return;
            }

            IReadOnlyList<string> lines;
            try
            {
                lines = await Task.Run(() => ChatLogLibrary.Read(day));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                lines = [$"This day could not be read: {exception.Message}"];
            }

            if (reading != _reading)
            {
                return;
            }

            LineList.ItemsSource = lines;
            CopyButton.IsEnabled = lines.Count > 0;
            LineList.ScrollIntoView(0);
        }

        private void OnEarlierClick(object? sender, RoutedEventArgs e) => DayBox.SelectedIndex++;

        private void OnLaterClick(object? sender, RoutedEventArgs e) => DayBox.SelectedIndex--;

        private void OnLinesChanged(object? sender, SelectionChangedEventArgs e)
        {
            CopyButton.Content = LineList.SelectedItems is { Count: > 0 } ? "Copy the chosen lines" : "Copy";
        }

        private void OnLineKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                OnCopyClick(sender, e);
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            // By position: the same line can be there twice
            var chosen = LineList.Selection.SelectedIndexes.Order().ToArray();
            var lines = LineList.ItemsSource?.OfType<string>().ToArray() ?? [];
            var copied = chosen.Length > 0 ? [.. chosen.Where(index => index < lines.Length).Select(index => lines[index])] : lines;
            if (copied.Length == 0 || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, copied));
                StatusText.Text = copied.Length == 1 ? "Copied one line." : $"Copied {copied.Length} lines.";
            }
            catch (Exception exception)
            {
                StatusText.Text = $"Could not copy: {exception.Message}";
            }
        }

        private async void OnDeleteDayClick(object? sender, RoutedEventArgs e)
        {
            if (ChatList.SelectedItem is SavedChat chat && DayBox.SelectedItem is SavedChatDay day)
            {
                // The only day is the whole chat
                var isAll = chat.Days.Count == 1;
                await DeleteAsync($"Delete what is saved of {chat.Name} on {day}?", day.Paths, isAll, isAll ? chat : null);
            }
        }

        private async void OnDeleteChatClick(object? sender, RoutedEventArgs e)
        {
            if (ChatList.SelectedItem is SavedChat shown
                && (await ListNowAsync()).FirstOrDefault(other => ChatLogNames.Key(other.Name) == ChatLogNames.Key(shown.Name)) is { } chat)
            {
                await DeleteAsync($"Delete all that is saved of {chat.Name}, {chat.Detail}?", [.. chat.Days.SelectMany(static day => day.Paths)], forget: true, chat);
            }
        }

        private async void OnDeleteAllClick(object? sender, RoutedEventArgs e)
        {
            if (Source is { } source && await ListNowAsync() is { Count: > 0 } chats)
            {
                // Also those the name filter hides
                await DeleteAsync(
                    $"Delete every saved chat in {source.Folder}? There {(chats.Count == 1 ? "is 1" : $"are {chats.Count}")}.",
                    [.. chats.SelectMany(static chat => chat.Days).SelectMany(static day => day.Paths)],
                    forget: true,
                    null);
            }
        }

        /// <summary>What is saved at this moment: a chat may have started, or a day, since the list was made.</summary>
        private async Task<IReadOnlyList<SavedChat>> ListNowAsync()
        {
            var folder = Source?.Folder ?? string.Empty;
            try
            {
                return await Task.Run(() =>
                {
                    ChatLogService.Flush();
                    return ChatLogLibrary.List(folder);
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The saved chats could not be read: " + exception.Message;
                return [];
            }
        }

        /// <param name="forget">Takes <paramref name="chat"/>, or all chats without one, out of the list of past conversations.</param>
        private async Task DeleteAsync(string question, IReadOnlyList<string> paths, bool forget, SavedChat? chat)
        {
            if (Source is not { } source
                || await new ConfirmWindow(
                    "Delete saved chats",
                    question + "\n\nThis cannot be undone. Only the files on this computer are deleted, not what Second Life itself remembers of a chat.",
                    "Delete",
                    "Keep").ShowDialog<bool>(this) == false)
            {
                return;
            }

            StatusText.Text = "Deleting…";
            var left = await ChatLogService.DeleteAsync(paths);
            DiagnosticsHub.Record("saved-chats", "Deleted.", new { files = paths.Count - left.Count, left = left.Count });
            var news = left.Count == 0 ? "Deleted. " : $"{left.Count} of {paths.Count} files could not be deleted; another program may have them open. ";
            if (forget && left.Count == 0 && _owner is { } owner)
            {
                try
                {
                    await owner.ForgetConversationsAsync(source.Folder, chat);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    news += $"The list of past conversations could not be changed: {exception.Message} ";
                }
            }

            var index = ChatList.SelectedIndex;
            var shown = ChatList.SelectedItem as SavedChat;
            await ListAsync(news);
            if (shown is not null && ChatList.Items.OfType<SavedChat>().Any(other => other.Name == shown.Name) == false)
            {
                ChatList.ChooseNear(index);
            }
        }

        private void OnSearchClick(object? sender, RoutedEventArgs e)
        {
            if (Source is { } source)
            {
                (Owner as MainWindow)?.ShowChatLogSearch(source.Folder);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
