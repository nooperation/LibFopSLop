using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Object Weights (OW1, <c>LLFloaterObjectWeights</c>), opened from the Edit window's land impact line.</summary>
    public partial class ObjectWeightsWindow : Window
    {
        public ObjectWeightsWindow()
        {
            InitializeComponent();
        }

        public ObjectWeightsWindow(ObjectWeightsViewModel weights)
            : this()
        {
            Weights = weights;
            DataContext = weights;
            Opened += (_, _) => _ = weights.RefreshAsync();
        }

        public ObjectWeightsViewModel? Weights { get; }

        private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = Weights?.RefreshAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
