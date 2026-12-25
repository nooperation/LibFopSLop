using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Personal lighting (<c>floater_adjust_environment.xml</c>): the sky controls of <see cref="WorldPersonalSky.Fields"/>,
    /// the cloud image and the water image. Opening captures the current sky; closing keeps the personal sky (as the
    /// official floater does); Reset drops it.
    /// </summary>
    public partial class PersonalLightingWindow : Window, IEnvironmentEditorHost
    {
        private readonly MainViewModel? _owner;

        public PersonalLightingWindow()
        {
            InitializeComponent();
        }

        public PersonalLightingWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            Opened += (_, _) => Begin(owner);
        }

        MainViewModel? IEnvironmentEditorHost.Session => _owner;

        private void Begin(MainViewModel owner)
        {
            var active = owner.BeginPersonalLighting();
            FieldPanel.IsEnabled = active;
            ResetButton.IsEnabled = active;
            if (active == false)
            {
                StatusText.Text = "No environment has loaded yet; try again in a moment.";
                return;
            }

            SkyPanel.DataContext = owner.CreatePersonalFields(SettingsEditorKind.Sky).Tabs[0];
            WaterPanel.DataContext = owner.CreatePersonalFields(SettingsEditorKind.Water).Tabs[0];
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            _owner?.ResetPersonalLighting();
            Close();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
