using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private (ulong Region, int LocalId) _enteredParcel;

        /// <summary>Whose lines nearby chat shows; an index of <see cref="ShownSenders"/>.</summary>
        public int NearbyChatShows
        {
            get => _nearbyConversation.ShownSendersIndex;
            set
            {
                if (value < 0 || value == _nearbyConversation.ShownSendersIndex)
                {
                    return;
                }

                _nearbyConversation.ShownSendersIndex = value;
                _settings.NearbyChatShows = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Tells the name of a parcel once, when the user gets there (<see cref="ViewerSettings.AnnounceParcels"/>).</summary>
        private void NoteParcelEntered(ulong regionHandle, SimParcelProperties parcel)
        {
            var entered = (regionHandle, parcel.LocalId);
            if (_enteredParcel == entered)
            {
                return;
            }

            _enteredParcel = entered;
            if (_settings.AnnounceParcels == false || RlvHidesLocation)
            {
                return;
            }

            var message = AddMessageTo(_nearbyConversation, "Parcel", Guid.Empty, $"You are on {ParcelName.Trim()}", ChatMessageKind.System, markUnread: false, isOwn: false, senderKind: ChatSenderKind.System);
            if (_settings.AnnounceOnlyWhenUnfocused == false || IsWindowActive == false)
            {
                Announcer.Announce(message.AccessibleText, AnnouncementPriority.Polite, message.TextToHear(_settings));
            }

            DiagnosticsHub.Record("land", "Parcel entered.", new { parcel = ParcelName, parcel.LocalId });
        }
    }
}
