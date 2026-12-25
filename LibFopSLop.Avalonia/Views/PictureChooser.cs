using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The picture of a pick or an ad: shows it, changes it to one from the inventory, or takes it away.</summary>
    public sealed class PictureChooser : StackPanel
    {
        private readonly Image _image = new() { Width = 128, Height = 96, Stretch = Stretch.Uniform };
        private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        private readonly Button _clear = new() { Content = "No picture" };
        private MainViewModel? _owner;

        public PictureChooser()
        {
            Orientation = Orientation.Horizontal;
            Spacing = 10;
            _note.Classes.Add("muted");
            AutomationProperties.SetName(_image, "Chosen picture");
            var choose = new Button { Content = "Choose picture…" };
            choose.Click += (_, _) => Choose();
            _clear.Click += (_, _) => _ = ShowAsync(Guid.Empty);
            Children.Add(new Border { Classes = { "panel" }, Padding = new Thickness(4), Child = _image });
            Children.Add(new StackPanel
            {
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { choose, _clear } }, _note },
            });
        }

        public Guid PictureId { get; private set; }

        public event EventHandler? PictureChanged;

        public void Attach(MainViewModel owner, Guid pictureId)
        {
            _owner = owner;
            _ = ShowAsync(pictureId);
        }

        private void Choose()
        {
            if (_owner is { } owner && TopLevel.GetTopLevel(this) is Window window)
            {
                // The editor is modal, so its picker has to be too
                _ = new InventoryItemPickerWindow(owner, InventoryPickKind.Texture, pictureId => _ = ShowAsync(pictureId)).ShowDialog(window);
            }
        }

        private async Task ShowAsync(Guid pictureId)
        {
            PictureId = pictureId;
            PictureChanged?.Invoke(this, EventArgs.Empty);
            _image.Source = null;
            _clear.IsEnabled = pictureId != Guid.Empty;
            _note.Text = pictureId == Guid.Empty ? "No picture." : "Loading the picture…";
            if (pictureId == Guid.Empty || _owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var picture = await _owner.Textures.GetTextureAsync(client, pictureId, _owner.SessionToken).ConfigureAwait(true);
                if (PictureId == pictureId)
                {
                    _image.Source = picture;
                    _note.Text = string.Empty;
                }
            }
            catch (Exception exception)
            {
                if (PictureId == pictureId)
                {
                    _note.Text = $"The picture could not be shown: {ErrorText.Describe(exception)}";
                }
            }
        }
    }
}
