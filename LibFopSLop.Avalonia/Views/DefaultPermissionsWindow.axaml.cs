using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// LLFloaterPermsDefault (floater_perms_default.xml): next-owner copy/modify/transfer, share with group and allow
    /// anyone to copy for each content category. OK stores the rows and sends the Objects row; Cancel discards edits.
    /// </summary>
    public partial class DefaultPermissionsWindow : Window
    {
        public DefaultPermissionsWindow()
            : this(new DefaultPermissionsViewModel(null))
        {
        }

        public DefaultPermissionsWindow(DefaultPermissionsViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = viewModel;
            InitializeComponent();
        }

        public DefaultPermissionsViewModel ViewModel { get; }

        /// <summary>The OK button: apply then close.</summary>
        public void Accept()
        {
            ViewModel.Apply();
            Close();
        }

        private void OnOkClick(object? sender, RoutedEventArgs e) => Accept();

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    }
}
