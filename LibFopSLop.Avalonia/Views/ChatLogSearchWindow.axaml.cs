using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record ChatLogHitRow(ChatLogHit Hit)
    {
        public string Line => Hit.Line;

        public string Conversation => Hit.Conversation;

        public override string ToString() => $"{Conversation}: {Line}";
    }

    /// <summary>Searches every saved transcript and shows the chat around a found line (<see cref="ChatLogSearch"/>).</summary>
    public partial class ChatLogSearchWindow : Window
    {
        private readonly string _folder = string.Empty;
        private CancellationTokenSource? _search;

        public ChatLogSearchWindow()
        {
            InitializeComponent();
        }

        /// <param name="folder">The folder with the saved chats.</param>
        /// <param name="canImport">Whether an account is there to copy other chats to.</param>
        public ChatLogSearchWindow(string folder, bool canImport)
            : this()
        {
            _folder = folder;
            ImportButton.IsVisible = canImport;
            HitList.SelectionChanged += OnHitSelected;
            Opened += (_, _) => QueryBox.Focus();
            Closed += (_, _) => _search?.Cancel();
            StatusText.Text = Directory.Exists(folder)
                ? "Type a word or phrase and press Enter."
                : "There are no saved chats. Turn on chat logging in Preferences to keep them.";
        }

        public string Folder => _folder;

        private async void OnSearchClick(object? sender, RoutedEventArgs e)
        {
            var text = QueryBox.Text?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                return;
            }

            _search?.Cancel();
            var search = _search = new CancellationTokenSource();
            StatusText.Text = "Searching…";
            HitList.ItemsSource = null;
            ContextBox.Text = string.Empty;
            try
            {
                var result = await Task.Run(() =>
                {
                    ChatLogService.Flush();
                    return ChatLogSearch.Search(_folder, text, search.Token);
                }, search.Token);
                if (search.IsCancellationRequested)
                {
                    return;
                }

                HitList.ItemsSource = result.Hits.Select(hit => new ChatLogHitRow(hit)).ToList();
                StatusText.Text = result.Truncated
                    ? $"The newest {result.Hits.Count} lines are shown; there are more. Add a word to narrow it down."
                    : result.Hits.Count == 0
                        ? $"Nothing found in {result.FilesRead} saved chats."
                        : $"{result.Hits.Count} {(result.Hits.Count == 1 ? "line" : "lines")} found in {result.FilesRead} saved chats.";
            }
            catch (OperationCanceledException)
            {
                // A newer search replaced this one, or the window closed
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The saved chats could not be read: " + exception.Message;
            }
        }

        private async void OnHitSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (HitList.SelectedItem is not ChatLogHitRow { Hit: var hit })
            {
                return;
            }

            try
            {
                var (text, offset) = await Task.Run(() => ChatLogSearch.ReadContext(hit));
                if (HitList.SelectedItem is not ChatLogHitRow { Hit: var current } || current != hit)
                {
                    return;
                }

                ContextBox.Text = text;
                ContextBox.SelectionStart = Math.Min(offset, text.Length);
                ContextBox.SelectionEnd = Math.Min(offset + hit.Line.Length, text.Length);
                ContextBox.CaretIndex = ContextBox.SelectionEnd;
                ContextBox.SelectionStart = Math.Min(offset, text.Length);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ContextBox.Text = "This chat can no longer be read: " + exception.Message;
            }
        }

        private void OnImportClick(object? sender, RoutedEventArgs e) => (Owner as MainWindow)?.ShowChatLogImport();

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
