using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The panels at the sides of the main window: which are shown, and the buttons under the list of chats.</summary>
    public sealed partial class MainViewModel
    {
        public bool ShowsChatsPanel
        {
            get => _settings.HideChatsPanel == false;
            set
            {
                if (value == ShowsChatsPanel)
                {
                    return;
                }

                _settings.HideChatsPanel = value == false;
                OnSidePanelChanged(nameof(ShowsChatsPanel), nameof(ChatsPanelVisible));
            }
        }

        public bool ShowsPeoplePanel
        {
            get => _settings.HidePeoplePanel == false;
            set
            {
                if (value == ShowsPeoplePanel)
                {
                    return;
                }

                _settings.HidePeoplePanel = value == false;
                OnSidePanelChanged(nameof(ShowsPeoplePanel), nameof(PeoplePanelVisible));
            }
        }

        public bool ChatsPanelVisible => UiControlsVisible && ShowsChatsPanel;

        public bool PeoplePanelVisible => UiControlsVisible && ShowsPeoplePanel;

        public IReadOnlySet<string> ShownSideButtons => SideButtons.Shown(_settings.SideButtonChanges);

        public void ShowSideButton(string id, bool show)
        {
            _settings.SideButtonChanges = SideButtons.Change(_settings.SideButtonChanges, id, show);
            OnSideButtonsChanged();
        }

        public void ShowUsualSideButtons()
        {
            _settings.SideButtonChanges = [];
            OnSideButtonsChanged();
        }

        private void OnSideButtonsChanged()
        {
            _settings.Save();
            OnPropertyChanged(nameof(ShownSideButtons));
            DiagnosticsHub.Record("side-buttons", "Buttons changed.", new { shown = ShownSideButtons, changes = _settings.SideButtonChanges });
        }

        private void OnSidePanelChanged(string setting, string visible)
        {
            _settings.Save();
            OnPropertyChanged(setting);
            OnPropertyChanged(visible);
        }
    }
}
