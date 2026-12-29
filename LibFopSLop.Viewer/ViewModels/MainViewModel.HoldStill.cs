using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Hold still": the pose of the appearance editor (ANIM_AGENT_CUSTOMIZE) without the editor, to fit attachments. It has
    /// a higher priority than what animation overriders play and ends in a still picture (llanimationstates.cpp:55).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private bool _holdsStill;
        // The region has confirmed the pose, so its end is the end of holding still
        private bool _isHoldingSeen;

        public bool HoldsStill
        {
            get => _holdsStill;
            set
            {
                if (value == _holdsStill || (value && _session.Client is null))
                {
                    OnPropertyChanged();
                    return;
                }

                SetHoldsStill(value);
                if (_session.Client is { } client && _customizingAppearance == false)
                {
                    _ = SignalCustomizeAnimationAsync(client, value, turnsBack: false);
                }

                Announcer.Announce(value ? "Holding still." : "Moving again.", AnnouncementPriority.Polite);
                DiagnosticsHub.Record("hold-still", value ? "Holding still." : "Moving again.", null);
            }
        }

        private void SetHoldsStill(bool value)
        {
            _holdsStill = value;
            _isHoldingSeen = false;
            OnPropertyChanged(nameof(HoldsStill));
        }

        /// <summary>Something else, such as "Stop animating me", may end the pose.</summary>
        private void ObserveHoldingStill(AvatarAnimationState state)
        {
            if (_holdsStill == false || state.AvatarId != _selfId)
            {
                return;
            }

            var isPlaying = state.Animations.Any(static animation => animation.Id == AnimationsClient.CustomizeAnimationId);
            if (_isHoldingSeen && isPlaying == false)
            {
                SetHoldsStill(false);
            }
            else
            {
                _isHoldingSeen |= isPlaying;
            }
        }
    }
}
