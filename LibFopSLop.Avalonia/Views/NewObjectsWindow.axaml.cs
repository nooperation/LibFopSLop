using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Size, material, look and flags of objects made with Build. What is set here holds at once.</summary>
    public partial class NewObjectsWindow : Window
    {
        private readonly ViewerSettings? _settings;

        public NewObjectsWindow()
        {
            InitializeComponent();
        }

        public NewObjectsWindow(ViewerSettings settings)
            : this()
        {
            _settings = settings;
            DataContext = settings.NewObjects;
            Closed += (_, _) =>
            {
                settings.NewObjects.Checked();
                settings.Save();
            };
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            if (_settings is not null)
            {
                _settings.NewObjects = new NewObjectDefaults();
                DataContext = _settings.NewObjects;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
