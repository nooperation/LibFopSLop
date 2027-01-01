using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>A window with environment controls: gives them the session their pickers need.</summary>
    internal interface IEnvironmentEditorHost
    {
        MainViewModel? Session { get; }
    }

    /// <summary>The colours, textures and sliders of one <see cref="EnvironmentEditorTab"/>.</summary>
    public partial class EnvironmentFieldPanel : UserControl
    {
        public EnvironmentFieldPanel()
        {
            InitializeComponent();
        }

        private void OnColorClick(object? sender, RoutedEventArgs e)
        {
            if (Facts.GetCanChange(this) == false)
            {
                SayAside.Say(this, "Read-only.");
            }
            else if (sender is Control { DataContext: EnvironmentEditorColorRow row } && FindHost() is var (window, session))
            {
                ColorPickerWindow.Open(window, session, row.Color, row.SetColor);
            }
        }

        private void OnTextureClick(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: EnvironmentEditorTextureRow row } && FindHost() is var (window, session))
            {
                new InventoryItemPickerWindow(session, InventoryPickKind.Texture, assetId =>
                {
                    row.Text = assetId.ToString("D");
                    row.CommitCommand.Execute(null);
                }, row.Label).Show(window);
            }
        }

        private void OnNumberLeft(object? sender, RoutedEventArgs e) => TakeNumber(sender as TextBox);

        private void OnNumberKeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not TextBox { DataContext: EnvironmentEditorFieldRow row } box)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                TakeNumber(box);
                box.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && box.Text != row.ValueText)
            {
                box.SetCurrentValue(TextBox.TextProperty, row.ValueText);
                e.Handled = true;
            }
        }

        private static void TakeNumber(TextBox? box)
        {
            if (box is { DataContext: EnvironmentEditorFieldRow row })
            {
                row.TrySetText(box.Text);
                box.SetCurrentValue(TextBox.TextProperty, row.ValueText);
            }
        }

        private (Window Window, MainViewModel Session)? FindHost() =>
            TopLevel.GetTopLevel(this) is Window window && window is IEnvironmentEditorHost { Session: { } session } ? (window, session) : null;
    }
}
