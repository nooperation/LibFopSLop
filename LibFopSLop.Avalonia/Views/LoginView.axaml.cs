using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

        private void OnPasswordKeyDown(object? sender, KeyEventArgs e)
        {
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
