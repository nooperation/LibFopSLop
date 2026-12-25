namespace LibFopSLop.Avalonia.ViewModels
{
    public partial class MainViewModel
    {
        private bool _uiControlsVisible = true;

        /// <summary>
        /// Me > Hide all controls (View.ToggleUI, llviewermenu.cpp:4848-4887; LLViewerWindow::setUIVisibility,
        /// llviewerwindow.cpp:6383-6405): false leaves only the world view. Session-only, like HideUIControls in use.
        /// </summary>
        public bool UiControlsVisible
        {
            get => _uiControlsVisible;
            set
            {
                if (SetProperty(ref _uiControlsVisible, value))
                {
                    OnPropertyChanged(nameof(ShowMainToolbar));
                    OnPropertyChanged(nameof(ChatsPanelVisible));
                    OnPropertyChanged(nameof(PeoplePanelVisible));
                }
            }
        }

        /// <summary>The top toolbar: shown with the main view unless all controls are hidden.</summary>
        public bool ShowMainToolbar => ShowMain && _uiControlsVisible;
    }
}
