using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>LLFloaterNotificationsTabbed (floater_notifications_tabbed.xml).</summary>
    public partial class NotificationsWindow : Window
    {
        public static readonly IValueConverter ExpandLabel =
            new FuncValueConverter<bool, string>(expanded => expanded ? "Less" : "More");

        public NotificationsWindow()
        {
            InitializeComponent();
        }

        public NotificationsWindow(NotificationHistoryViewModel history)
            : this()
        {
            History = history;
            DataContext = history;
        }

        public NotificationHistoryViewModel? History { get; }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
