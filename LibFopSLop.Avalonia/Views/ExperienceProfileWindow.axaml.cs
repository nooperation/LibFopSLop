using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Experience profile (XP1): loads the row and the resident's preference when opened, then the logo.</summary>
    public partial class ExperienceProfileWindow : Window
    {
        private readonly MainViewModel? _owner;

        public ExperienceProfileWindow()
        {
            InitializeComponent();
        }

        public ExperienceProfileWindow(MainViewModel owner, Guid experienceId)
            : this()
        {
            _owner = owner;
            ViewModel = new ExperienceProfileViewModel(owner, experienceId);
            DataContext = ViewModel;
            Opened += async (_, _) =>
            {
                await ViewModel.LoadAsync();
                await LoadLogoAsync();
            };
        }

        public ExperienceProfileViewModel? ViewModel { get; }

        private async Task LoadLogoAsync()
        {
            if (_owner is null || ViewModel is not { LogoId: var logoId } || logoId == Guid.Empty)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                if (await _owner.LoadTextureThumbnailAsync(logoId, timeout.Token) is { } bitmap)
                {
                    Logo.Source = bitmap;
                    Logo.IsVisible = true;
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
