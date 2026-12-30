using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>One picture, as large as the screen has room for, and closer with the fingers.</summary>
internal sealed class PicturePanel : Decorator
{
    // More than the short side of a phone shows, and a quarter of the memory of the largest ones
    private const int LargestSide = 1024;

    // Few are larger, and only one that is looked at closer needs the detail
    private const int CloserSide = 2048;

    private readonly Panel _room = new() { Margin = new Thickness(0, 0, 0, 16) };

    public PicturePanel(MainViewModel viewModel, Guid assetId, string name, Action close)
    {
        Child = PhoneStyle.PageOf(name, close, _room);
        _ = LoadAsync(viewModel, assetId, name);
    }

    private async Task LoadAsync(MainViewModel viewModel, Guid assetId, string name)
    {
        Say("Loading…");
        try
        {
            var picture = viewModel.Client is { } client && assetId != Guid.Empty
                ? await viewModel.Textures.GetTextureAsync(client, assetId, viewModel.SessionToken, LargestSide).ConfigureAwait(true)
                : null;
            if (picture is null)
            {
                Say("The picture could not be loaded.");
                return;
            }

            var image = new ZoomPicture(picture);
            if (Math.Max(picture.PixelSize.Width, picture.PixelSize.Height) >= LargestSide)
            {
                image.CameCloser += LoadMore;
            }

            AutomationProperties.SetName(image, name);
            _room.Children.Clear();
            _room.Children.Add(image);

            async void LoadMore()
            {
                image.CameCloser -= LoadMore;
                try
                {
                    if (viewModel.Client is { } again && await viewModel.Textures.GetTextureAsync(again, assetId, viewModel.SessionToken, CloserSide).ConfigureAwait(true) is { } larger)
                    {
                        image.Replace(larger);
                    }
                }
                catch (Exception exception)
                {
                    // It stays as it is
                    DiagnosticsHub.Record("picture", "No more detail.", new { assetId, error = ErrorText.Describe(exception) });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Say(ErrorText.Describe(exception));
        }
    }

    private void Say(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.HorizontalAlignment = HorizontalAlignment.Center;
        line.VerticalAlignment = VerticalAlignment.Center;
        line.Margin = new Thickness(16);
        _room.Children.Clear();
        _room.Children.Add(line);
    }
}
