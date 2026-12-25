using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>File, Try a model; the same from an object's menu.</summary>
public partial class MainWindow
{
    private void OnLocalModelsClick(object? sender, RoutedEventArgs e) => ShowLocalModels(null, string.Empty);

    /// <summary>Opens (or focuses) the window, for an object when one is given.</summary>
    public LocalModelWindow? ShowLocalModels(Guid? objectId, string objectName)
    {
        if (_viewModel is null)
        {
            return null;
        }

        var window = OwnedWindows.OfType<LocalModelWindow>().FirstOrDefault();
        if (window is null)
        {
            window = new LocalModelWindow(_viewModel);
            window.Show(this);
        }
        else
        {
            window.Activate();
        }

        if (objectId is { } id)
        {
            window.SetObject(id, objectName);
        }

        return window;
    }
}
