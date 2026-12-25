using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>File, New scripts begin with: this text, or what the grid puts there.</summary>
    public partial class EditorWindow
    {
        private void OnNewScriptTextMenuOpened(object? sender, RoutedEventArgs e)
        {
            NewScriptUsualItem.IsEnabled = ViewModel?.Owner.HasNewScriptText(IsLuau) == true;
        }

        private void OnNewScriptTextClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not { Owner: var owner } || sender is not MenuItem { Tag: string choice })
            {
                return;
            }

            var language = IsLuau ? "Lua" : "LSL";
            var isThis = choice == "this";
            if (isThis && string.IsNullOrWhiteSpace(CurrentText))
            {
                ViewModel.ReportStatus("There is no text to begin with.");
                return;
            }

            owner.SetNewScriptText(IsLuau, isThis ? CurrentText : null);
            ViewModel.ReportStatus(isThis ? $"Your new {language} scripts begin with this text." : $"Your new {language} scripts begin with the usual text again.");
        }
    }
}
