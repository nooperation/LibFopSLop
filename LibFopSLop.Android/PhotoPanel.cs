using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>A picture that was just taken in the 3D world, to be looked at, kept or sent on. Left without either it is gone.</summary>
internal sealed class PhotoPanel : Decorator, IReleasable
{
    private readonly byte[] _jpeg;
    private readonly Bitmap _picture;
    private readonly Action<string> _tell;
    private readonly Button _save;
    private bool _isBusy;

    public PhotoPanel(byte[] jpeg, Action close, Action<string> tell)
    {
        _jpeg = jpeg;
        _tell = tell;
        using (var stream = new MemoryStream(jpeg))
        {
            _picture = new Bitmap(stream);
        }

        var image = new ZoomPicture(_picture);
        AutomationProperties.SetName(image, "The picture you took");
        _save = PhoneStyle.Button("Save", () => _ = SaveAsync(), isMain: true);
        var share = PhoneStyle.Button("Share", () => _ = ShareAsync());
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Margin = new Thickness(16, 12, 16, 16) };
        Grid.SetColumn(share, 2);
        buttons.Children.Add(_save);
        buttons.Children.Add(share);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var content = new DockPanel();
        content.Children.Add(buttons);
        content.Children.Add(image);
        Child = PhoneStyle.PageOf("Your picture", close, content);
    }

    public void Release()
    {
        // Off the screen first, which still draws it
        Child = null;
        _picture.Dispose();
    }

    private async Task SaveAsync()
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        _save.IsEnabled = false;
        try
        {
            await Task.Run(() => SharedFiles.SaveToGallery(_jpeg)).ConfigureAwait(true);
            _save.Content = "Saved";
            _tell("It is among the pictures on your phone.");
            DiagnosticsHub.Record("snapshot", "Snapshot saved on the phone.", new { bytes = _jpeg.Length });
        }
        catch (Exception exception)
        {
            _save.IsEnabled = true;
            Failed("It was not saved.", exception);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task ShareAsync()
    {
        if (_isBusy || MainActivity.Current is not { } activity)
        {
            return;
        }

        _isBusy = true;
        try
        {
            var file = await Task.Run(() => SharedFiles.KeepForSharing(_jpeg)).ConfigureAwait(true);
            SharedFiles.Share(activity, file);
        }
        catch (Exception exception)
        {
            Failed("It cannot be shared.", exception);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void Failed(string what, Exception exception)
    {
        _tell(what);
        DiagnosticsHub.Record("snapshot", what, new { error = exception.Message });
    }
}
