using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Draws only friends, or nobody else at all: for pictures, and for slow computers in a crowd. Ends with the session.</summary>
    public sealed partial class MainViewModel
    {
        private ShownPeople _shownPeople;

        public ShownPeople ShownPeople
        {
            get => _shownPeople;
            set
            {
                if (SetProperty(ref _shownPeople, value) == false)
                {
                    return;
                }

                RefreshHiddenAvatarSet();
                DiagnosticsHub.Record("shown-people", "Who is drawn has changed.", new { shown = value.ToString(), friends = _friendMap.Count });
                if (IsConnected)
                {
                    var text = value switch
                    {
                        ShownPeople.Friends => "Only friends are drawn in the world now. The nearby list still shows everybody.",
                        ShownPeople.Nobody => "Nobody but you is drawn in the world now. The nearby list still shows everybody.",
                        _ => "Everybody is drawn in the world again.",
                    };
                    AddSystemNotice(text);
                }
            }
        }

        private HiddenAvatarSet HideAvatars(IEnumerable<Guid> blocked) => new(blocked, _shownPeople, _friendMap.Keys, _selfId);

        private void HandleFriendsForShownPeople()
        {
            if (_shownPeople == ShownPeople.Friends)
            {
                RefreshHiddenAvatarSet();
            }
        }
    }
}
