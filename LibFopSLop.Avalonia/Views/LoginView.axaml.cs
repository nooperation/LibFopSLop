using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class LoginView : UserControl
    {
        public LoginView()
        {
            InitializeComponent();
        }

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            FocusFirstField();
        }

        public void FocusFirstField()
        {
            if (DataContext is LoginViewModel viewModel)
            {
                if (string.IsNullOrEmpty(viewModel.AccountName))
                {
                    AccountNameBox.Focus();
                }
                else
                {
                    PasswordBox.Focus();
                }
            }
        }

        private void OnSavedChatsClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowSavedChats();

        private void OnGridStatusClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowGridStatus();

        // The places depend on the account name that was typed
        private void OnStartMenuOpening(object? sender, EventArgs e)
        {
            if (sender is MenuFlyout menu && DataContext is LoginViewModel viewModel)
            {
                FillStartMenu(menu, viewModel);
            }
        }

        private static void FillStartMenu(MenuFlyout menu, LoginViewModel viewModel)
        {
            menu.Items.Clear();
            Add(new StartPlace("My last location", "last"));
            Add(new StartPlace("My home", "home"));
            var (favorites, recent) = viewModel.FindStartPlaces();
            AddGroup("Favourite places", favorites);
            AddGroup("Lately visited", recent);

            void AddGroup(string title, IReadOnlyList<StartPlace> places)
            {
                if (places.Count == 0)
                {
                    return;
                }

                menu.Items.Add(new Separator());
                menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
                foreach (var place in places)
                {
                    Add(place);
                }
            }

            void Add(StartPlace place)
            {
                // A text block, because an underscore in a name would become an access key
                var item = new MenuItem { Header = new TextBlock { Text = place.Name } };
                ToolTip.SetTip(item, place.Location);
                item.Click += (_, _) => viewModel.StartLocation = place.Location;
                menu.Items.Add(item);
            }
        }

        private void OnForgetAccountClick(object? sender, RoutedEventArgs e)
        {
            (DataContext as LoginViewModel)?.ForgetSavedAccount();
        }

        private void OnShortcutClick(object? sender, RoutedEventArgs e)
        {
            if (OperatingSystem.IsWindows() == false || DataContext is not LoginViewModel { ShortcutAccount: { } account } || AccountShortcut.Program is not { } program)
            {
                return;
            }

            try
            {
                // A test must not leave things on the desktop
                var folder = ViewerTestHooks.Enabled && Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_DESKTOP") is { Length: > 0 } test
                    ? test
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var path = AccountShortcut.Create(folder, account, program);
                ShortcutText.Text = $"Made \"{System.IO.Path.GetFileNameWithoutExtension(path)}\".";
                DiagnosticsHub.Record("shortcut", "Made.", new { path });
            }
            catch (System.IO.IOException exception)
            {
                ShortcutText.Text = exception.Message;
            }

            ShortcutText.IsVisible = true;
        }

        /// <summary>CapsKeyOn (notifications.xml:7280): only while the password is being typed.</summary>
        internal void ShowCapsLock() => CapsLockText.IsVisible = PasswordBox.IsKeyboardFocusWithin && CapsLock.IsOn;

        private void OnPasswordFocusChanged(object? sender, RoutedEventArgs e) => ShowCapsLock();

        private void OnPasswordKeyUp(object? sender, KeyEventArgs e) => ShowCapsLock();

        private void OnPasswordKeyDown(object? sender, KeyEventArgs e)
        {
            ShowCapsLock();
            if (e.Key != Key.Enter || DataContext is not LoginViewModel viewModel)
            {
                return;
            }

            if (viewModel.ConnectCommand.CanExecute(null))
            {
                viewModel.ConnectCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
