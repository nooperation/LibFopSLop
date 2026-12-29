using LibFopSLop.Avalonia.EditorLink;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private EditorLinkService? _editorLink;

        /// <summary>Scripts and objects that are open in Visual Studio Code. Nothing listens until something is.</summary>
        internal EditorLinkService EditorSharing => _editorLink ??= new EditorLinkService(this);
    }
}
