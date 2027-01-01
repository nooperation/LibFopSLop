using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Views;

/// <summary>Puts model files on objects, on this screen only. The objects keep them when the window closes.</summary>
public partial class LocalModelWindow : Window
{
    private readonly MainViewModel? _owner;
    private Guid _objectId;
    private string _objectName = string.Empty;
    private bool _isFilling;

    public LocalModelWindow()
    {
        InitializeComponent();
    }

    public LocalModelWindow(MainViewModel owner) : this()
    {
        _owner = owner;
        owner.LocalModelsChanged += OnModelsChanged;
        Closed += (_, _) => owner.LocalModelsChanged -= OnModelsChanged;
        Fill();
    }

    public void SetObject(Guid objectId, string objectName)
    {
        _objectId = objectId;
        _objectName = objectName;
        StatusText.Show(string.Empty);
        Fill();
    }

    /// <summary>Shows a file on the chosen object.</summary>
    public async Task OpenAsync(string path)
    {
        if (_owner is null || _objectId == Guid.Empty)
        {
            return;
        }

        ChooseButton.IsEnabled = false;
        StatusText.Show($"Reading {Path.GetFileName(path)}…");
        var problem = await _owner.PutLocalModelAsync(_objectId, _objectName, path);
        Fill();
        if (problem is not null)
        {
            StatusText.Show(problem);
        }
    }

    private void OnModelsChanged(object? sender, EventArgs e) => Fill();

    private void Fill()
    {
        if (_owner is null)
        {
            return;
        }

        _isFilling = true;
        var uses = _owner.LocalModels;
        var use = _owner.LocalModelOf(_objectId);
        ObjectText.Text = _objectId == Guid.Empty ? "Right-click an object and choose \"Try a model file…\"." : _objectName;
        ChooseButton.IsEnabled = _objectId != Guid.Empty;
        RemoveButton.IsEnabled = use is not null;
        PartBox.ItemsSource = use?.Model.Parts;
        PartBox.SelectedIndex = use?.PartIndex ?? -1;
        PartBox.IsEnabled = use?.Model.Parts.Count > 1;
        SizeBox.IsChecked = use?.UsesFileSize ?? true;
        SizeBox.IsEnabled = use is { Part.IsRigged: false };
        UseList.ItemsSource = uses;
        UseList.SelectedItem = use;
        _isFilling = false;
        if (use is not null)
        {
            StatusText.Show(Describe(use));
        }
    }

    internal static string Describe(LocalModelUse use)
    {
        if (use.Problem is { } problem)
        {
            return $"The file changed but cannot be read: {problem} The earlier shape stays.";
        }

        var part = use.Part;
        var words = new List<string>
        {
            part.IsRigged
                ? $"{Path.GetFileName(use.Model.Path)}: {part.Triangles:N0} triangles, moved by the bones of the avatar that wears the object."
                : $"{Path.GetFileName(use.Model.Path)}: {part.Triangles:N0} triangles, {part.Size.X:0.##} x {part.Size.Y:0.##} x {part.Size.Z:0.##} m.",
        };
        if (part.IsRigged == false && Math.Max(part.Size.X, Math.Max(part.Size.Y, part.Size.Z)) > ModelBuilder.MaximumPrimSize)
        {
            words.Add($"An object can be {ModelBuilder.MaximumPrimSize:0} m at most.");
        }

        words.AddRange(use.Model.Notes);
        return string.Join(" ", words);
    }

    private async void OnChooseClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Try a model file",
            FileTypeFilter = [new FilePickerFileType("Models") { Patterns = [.. ModelImporter.Extensions.Select(static extension => "*" + extension)] }],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            await OpenAsync(path);
        }
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        _owner?.RemoveLocalModel(_objectId);
        StatusText.Show("The object looks as it is again.");
    }

    private void OnChoiceChanged(object? sender, SelectionChangedEventArgs e) => Change();

    private void OnSizeChanged(object? sender, RoutedEventArgs e) => Change();

    private void Change()
    {
        if (_isFilling == false)
        {
            _owner?.ChangeLocalModel(_objectId, PartBox.SelectedIndex, SizeBox.IsChecked == true);
        }
    }

    private void OnUseSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_isFilling == false && UseList.SelectedItem is LocalModelUse use)
        {
            SetObject(use.ObjectId, use.ObjectName);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
