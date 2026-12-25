using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ShortcutsWindow : Window
    {
        private readonly MainWindow? _main;

        public ShortcutsWindow(MainWindow main)
            : this()
        {
            _main = main;
            ShowShortcuts();
            Activated += (_, _) => ShowShortcuts();
        }

        public ShortcutsWindow()
        {
            InitializeComponent();
            ShortcutText.Text = ViewerShortcuts.Describe();
            Opened += (_, _) =>
            {
                ShortcutText.Focus();
                ShortcutText.CaretIndex = 0;
            };
        }

        private void OnSearchChanged(object? sender, TextChangedEventArgs e) => ShowShortcuts();

        private void OnChangeKeysClick(object? sender, RoutedEventArgs e)
        {
            _main?.ShowKeys(_main);
            Close();
        }

        private void ShowShortcuts()
        {
            var own = _main is null ? [] : KeyActions.All.Concat(_main.ListMenuActions())
                .Where(action => _main.OwnKeys.IsChanged(action.Id))
                .Select(action => new ViewerShortcut("Changed by you, in place of the usual keys below", _main.OwnKeys.ChordOf(action.Id)?.ToString() ?? "No key", action.Name + "."));
            var found = ViewerShortcuts.Describe(SearchBox.Text, own);
            ShortcutText.Text = found.Length == 0 ? "No shortcut has these words." : found;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
