using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>A material of the inventory (<c>LLMaterialEditor</c>).</summary>
    public partial class MaterialItemWindow : Window
    {
        private readonly MaterialItemViewModel? _viewModel;

        public MaterialItemWindow()
        {
            InitializeComponent();
        }

        public MaterialItemWindow(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
            : this()
        {
            var viewModel = _viewModel = new MaterialItemViewModel(owner, itemId, name, source, inObject);
            viewModel.PromptNameAsync = async initial => await new TextPromptWindow("Save material as", "Name for the new material", initial).ShowDialog<string?>(this);
            DataContext = viewModel;
            Title = $"Material — {name}";
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MaterialItemViewModel.Name))
                {
                    Title = $"Material — {viewModel.Name}";
                }
            };
            Opened += async (_, _) => await viewModel.LoadAsync();
            UnsavedChanges.Guard(this, () => viewModel.HasUnsavedChanges ? $"The changes to {viewModel.Name} are" : null, viewModel.TrySaveAsync, () => viewModel.CanSave);
            Closed += (_, _) => viewModel.Dispose();
        }

        private void OnPickClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && sender is Control { DataContext: MaterialItemTexture row })
            {
                new InventoryItemPickerWindow(viewModel.Session, InventoryPickKind.Texture, items => row.TextureId = items[0].AssetId!.Value,
                    row.Label, allowsSeveral: false, MaterialItemViewModel.AcceptsTexture).Show(this);
            }
        }

        private void OnBaseColorClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                ColorPickerWindow.Open(this, viewModel.Session, viewModel.BaseColor, color => viewModel.BaseColor = color);
            }
        }

        private void OnGlowColorClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                ColorPickerWindow.Open(this, viewModel.Session, viewModel.GlowColor, color => viewModel.GlowColor = color);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
