using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record KeptMessageRow(KeptMessage Message, string Sender)
    {
        private string Time => Message.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

        public string Heading => $"{Sender}, {Time}, {Message.Conversation}";

        public string AccessibleName => $"{Heading}: {Message.Text}";

        public string Line => $"[{Time}] {Sender}: {Message.Text}";
    }

    /// <summary>The chat messages the user keeps to find again.</summary>
    public partial class KeptMessagesWindow : Window
    {
        private readonly MainViewModel? _owner;

        public KeptMessagesWindow()
        {
            InitializeComponent();
        }

        public KeptMessagesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            owner.KeptMessagesChanged += OnKeptMessagesChanged;
            Closed += (_, _) => owner.KeptMessagesChanged -= OnKeptMessagesChanged;
            Fill();
        }

        private void OnKeptMessagesChanged(object? sender, EventArgs e) => Fill();

        private void OnFilterChanged(object? sender, TextChangedEventArgs e) => Fill();

        private void Fill()
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var rows = owner.FindKeptMessages(FilterBox.Text).Select(message => new KeptMessageRow(message, owner.KeptMessageSender(message))).ToArray();
            var chosen = Selected().Select(static row => row.Message).ToHashSet();
            MessageList.ItemsSource = rows;
            foreach (var row in rows.Where(row => chosen.Contains(row.Message)))
            {
                MessageList.SelectedItems?.Add(row);
            }

            StatusText.Text = owner.KeptMessageCount == 0 ? "Right-click a chat message and choose Keep this message."
                : rows.Length == owner.KeptMessageCount ? $"{rows.Length} kept"
                : $"{rows.Length} of {owner.KeptMessageCount} kept";
            ShowActions();
        }

        private KeptMessageRow[] Selected() => MessageList.SelectedItems?.OfType<KeptMessageRow>().ToArray() ?? [];

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowActions();

        private void ShowActions()
        {
            CopyButton.IsEnabled = Selected().Length > 0;
            RemoveButton.IsEnabled = Selected().Length > 0;
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            // In the order they were said
            var rows = Selected().OrderBy(static row => row.Message.When).ToArray();
            if (rows.Length == 0 || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, rows.Select(static row => row.Line)));
                StatusText.Text = rows.Length == 1 ? "Copied one message." : $"Copied {rows.Length} messages.";
            }
            catch (Exception exception)
            {
                StatusText.Text = $"Could not copy: {exception.Message}";
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            var index = MessageList.SelectedIndex;
            _owner?.RemoveKeptMessages(Selected().Select(static row => row.Message).ToArray());
            MessageList.ChooseNear(index);
        }

        private void OnMessageContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is { } owner
                && (e.Source as global::Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is KeptMessageRow row
                && row.Message.SenderId != Guid.Empty)
            {
                ResidentMenu.Build(owner, this, row.Message.SenderId, row.Sender).Open(MessageList);
                e.Handled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
