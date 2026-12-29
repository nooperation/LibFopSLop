using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// What others sent can arrive before the sign-in is finished: the grid hands out what it kept while the account was
    /// signed out as soon as the block list is there. Handled at once, it would go into the last account's log, and the
    /// notification list would be emptied over it.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly List<ClientEvent> _signInEvents = [];

        internal static bool WaitsForSignIn(ClientEvent clientEvent)
        {
            return clientEvent is NearbyChatEvent
                or InstantMessageReceivedEvent
                or SystemInstantMessageEvent
                or InstantMessageNoticeEvent
                or ObjectInstantMessageEvent
                or DoNotDisturbMessageEvent
                or GroupNoticeEvent
                or GroupInvitationEvent
                or FriendshipOfferEvent
                or FriendshipAcceptedEvent
                or FriendshipDeclinedEvent
                or CallingCardOfferedEvent
                or InventoryOfferEvent
                or InventoryOfferResponseEvent
                or TeleportMessageEvent
                or TeleportLureBlockedEvent
                or ConferenceInvitationEvent
                or VoiceCallInvitationEvent
                or SimulatorAlertEvent;
        }

        private bool HoldForSignIn(ClientEvent clientEvent)
        {
            if (State != SessionState.Connecting || WaitsForSignIn(clientEvent) == false)
            {
                return false;
            }

            _signInEvents.Add(clientEvent);
            return true;
        }

        private void HandleSignInEvents()
        {
            if (_signInEvents.Count == 0)
            {
                return;
            }

            var waiting = _signInEvents.ToArray();
            _signInEvents.Clear();
            DiagnosticsHub.Record("sign-in", "Handling what arrived during the sign-in.", new
            {
                count = waiting.Length,
                kinds = waiting.CountBy(static item => item.GetType().Name).ToDictionary(),
            });
            foreach (var item in waiting)
            {
                try
                {
                    HandleClientEvent(item);
                }
                catch (Exception exception)
                {
                    // One bad message must not undo the sign-in or keep the others
                    ReportError(exception);
                }
            }
        }
    }
}
