using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record ChatLogSourceRow(ChatLogSource Source)
    {
        public string Title => $"{Source.Account.Replace('_', ' ')} in {Source.Viewer}";

        public string Detail => $"{Source.Files} {(Source.Files == 1 ? "chat" : "chats")}, {Math.Max(1, Source.Bytes / 1024):N0} KB";

        public override string ToString() => $"{Title}, {Detail}";
    }

    /// <summary>Copies the chats another viewer saved on this computer (<see cref="ChatLogImport"/>).</summary>
    public partial class ChatLogImportWindow : Window
    {
        private readonly MainViewModel? _owner;
        private CancellationTokenSource? _copy;

        public ChatLogImportWindow()
        {
            InitializeComponent();
        }

        public ChatLogImportWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            IntroText.Text = "Adds the chats another viewer saved to the saved chats of this account, "
                + $"in {owner.Settings.ResolvedChatLogDirectory}. The other viewer's files stay as they are, and nothing is added twice.";
            SourceList.SelectionChanged += (_, _) =>
            {
                if (SourceList.SelectedItem is ChatLogSourceRow row)
                {
                    FolderBox.Text = row.Source.Folder;
                }
            };
            Opened += async (_, _) => await FindAsync();
            Closed += (_, _) => _copy?.Cancel();
        }

        private async Task FindAsync()
        {
            StatusText.Text = "Looking for other viewers…";
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var rows = (await Task.Run(() => ChatLogImport.Find(roaming))).Select(source => new ChatLogSourceRow(source)).ToList();
            SourceList.ItemsSource = rows;
            StatusText.Text = rows.Count == 0
                ? "No chats of another viewer were found. Choose the folder they are in."
                : "Choose an account, or another folder.";
            var self = ResidentNameMatch.AccountName(_owner?.Settings.PathAccountName ?? string.Empty);
            SourceList.SelectedItem = rows.FirstOrDefault(row => ResidentNameMatch.AccountName(row.Source.Account.Replace('_', ' ')) == self);
        }

        private async void OnBrowseClick(object? sender, RoutedEventArgs e)
        {
            var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with the chats" });
            if (chosen is [var folder] && folder.TryGetLocalPath() is { } path)
            {
                SourceList.SelectedItem = null;
                FolderBox.Text = path;
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner || _copy is not null)
            {
                return;
            }

            var folder = FolderBox.Text?.Trim() ?? string.Empty;
            if (ChatLogImport.Files(folder).Count == 0)
            {
                StatusText.Text = folder.Length == 0 ? "Choose a folder first." : "There are no chats in this folder.";
                return;
            }

            var copy = _copy = new CancellationTokenSource();
            CopyButton.IsEnabled = false;
            BrowseButton.IsEnabled = false;
            Progress.IsVisible = true;
            StatusText.Text = "Copying…";
            try
            {
                var progress = new Progress<(int Done, int All)>(at => (Progress.Maximum, Progress.Value) = (at.All, at.Done));
                StatusText.Text = Describe(await owner.ImportChatLogsAsync(folder, progress, copy.Token));
            }
            catch (OperationCanceledException)
            {
                // The window closed. What was copied stays, and a second run adds the rest.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The chats could not be copied: " + exception.Message;
            }
            finally
            {
                _copy = null;
                CopyButton.IsEnabled = true;
                BrowseButton.IsEnabled = true;
                Progress.IsVisible = false;
            }
        }

        internal static string Describe(ChatLogImportResult result)
        {
            var parts = new List<string>
            {
                result.Added == 0 && result.Known == 0
                    ? "No messages with a date were found."
                    : $"{result.Added:N0} {(result.Added == 1 ? "message" : "messages")} added from {result.Files} {(result.Files == 1 ? "chat" : "chats")}.",
            };
            if (result.Known > 0)
            {
                parts.Add($"{result.Known:N0} were there already.");
            }

            if (result.Undated > 0)
            {
                parts.Add($"{result.Undated:N0} lines without a date were left out.");
            }

            if (result.Unread.Count > 0)
            {
                parts.Add($"Not readable: {string.Join(", ", result.Unread.Take(5))}{(result.Unread.Count > 5 ? "…" : string.Empty)}.");
            }

            return string.Join(' ', parts);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
