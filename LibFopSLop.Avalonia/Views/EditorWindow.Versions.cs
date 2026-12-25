using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Opens the earlier versions of the text.</summary>
    public partial class EditorWindow
    {
        private void OnVersionsClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not { } item)
            {
                return;
            }

            if (OwnedWindows.OfType<TextVersionsWindow>().FirstOrDefault() is { } open)
            {
                open.Close();
            }

            new TextVersionsWindow(this, item).Show(this);
        }

        /// <summary>Replaces the text by an earlier one; Ctrl+Z goes back, and only Save stores it.</summary>
        internal void PutVersion(string text)
        {
            if (ViewModel is not { CanSave: true } item || EditorText.IsReadOnly)
            {
                return;
            }

            ApplyEdit(new Scripting.ScriptTextEdit(0, (EditorText.Text ?? string.Empty).Length, text, 0));
            item.ReportStatus("This is an earlier version. Save to keep it.");
        }
    }
}
