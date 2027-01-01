using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The text, picture and price of a classified ad (panel_profile_classified.xml, floater_publish_classified.xml).</summary>
    public partial class ClassifiedEditorWindow : Window
    {
        private readonly ClassifiedEditRequest? _request;

        public ClassifiedEditorWindow()
        {
            InitializeComponent();
        }

        public ClassifiedEditorWindow(MainViewModel owner, ClassifiedEditRequest request)
            : this()
        {
            _request = request;
            HeadingText.Text = request.IsNew ? "New classified ad" : "Edit classified ad";
            NameBox.Text = request.Name;
            DescriptionBox.Text = request.Description;
            CategoryBox.ItemsSource = request.Categories;
            CategoryBox.SelectedItem = request.Categories.FirstOrDefault(category => category.CategoryId == request.Category);
            ContentBox.SelectedIndex = request.Moderate ? 1 : 0;
            RenewBox.IsChecked = request.Renews;
            PriceBox.Minimum = ClassifiedPlace.LowestPrice;
            PriceBox.Maximum = ClassifiedPlace.HighestPrice;
            PriceBox.Value = Math.Clamp(request.Price, ClassifiedPlace.LowestPrice, ClassifiedPlace.HighestPrice);
            PricePanel.IsVisible = request.IsNew;
            HereBox.IsVisible = request.IsNew == false;
            PlaceText.Text = request.IsNew ? $"The ad leads to where you are standing: {request.Location.Trim()}" : $"The ad leads to {request.Location}";
            SaveButton.Content = request.IsNew ? "Publish…" : "Save";
            Picture.Attach(owner, request.SnapshotId);
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (_request is not { } request)
            {
                return;
            }

            var name = NameBox.Text?.Trim() ?? string.Empty;
            if (ClassifiedPlace.NameProblem(name) is { } problem)
            {
                ProblemText.Show(problem);
                ProblemText.IsVisible = true;
                NameBox.Focus();
                return;
            }

            Close(new ClassifiedEditResult(
                name,
                DescriptionBox.Text ?? string.Empty,
                CategoryBox.SelectedItem is LoginClassifiedCategory category ? (uint)category.CategoryId : request.Category,
                ContentBox.SelectedIndex == 1,
                RenewBox.IsChecked == true,
                Picture.PictureId,
                (int)(PriceBox.Value ?? request.Price),
                HereBox.IsChecked == true));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
