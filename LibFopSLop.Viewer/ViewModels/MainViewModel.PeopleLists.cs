using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Lists of friends: which one the Friends panel shows, and who is on them.</summary>
    public sealed partial class MainViewModel
    {
        private const string EveryFriend = "All friends";
        private const string FriendsOnline = "Online now";
        private const int FixedFriendLists = 2;

        private string[] _friendListChoices = [EveryFriend, FriendsOnline];
        private int _friendListIndex;
        private Dictionary<Guid, uint> _listColors = [];

        public IReadOnlyList<string> FriendListChoices => _friendListChoices;

        /// <summary>The list the Friends panel shows.</summary>
        public int FriendListIndex
        {
            get => _friendListIndex;
            set
            {
                // A box says -1 while its choices are being replaced
                if (value >= 0 && value < _friendListChoices.Length && SetProperty(ref _friendListIndex, value))
                {
                    ApplyFriendList();
                }
            }
        }

        /// <summary>The user's own list that is shown; null for all friends and for those online.</summary>
        public string? ShownPeopleList => _friendListIndex >= FixedFriendLists ? _friendListChoices[_friendListIndex] : null;

        public bool ShowsPeopleList => ShownPeopleList is not null;

        public IReadOnlyList<string> PeopleListNames => PeopleLists.Names(_settings.PeopleLists);

        public bool IsOnPeopleList(string name, Guid agentId)
            => _settings.PeopleLists.TryGetValue(name, out var members) && members.Contains(agentId);

        /// <summary>Puts people on a list or takes them off; a list that is not there yet is made.</summary>
        public bool SetOnPeopleList(string name, IReadOnlyCollection<Guid> people, bool on)
        {
            if (on)
            {
                if (PeopleLists.Add(_settings.PeopleLists, name, people) is not { } known)
                {
                    return false;
                }

                name = known;
            }
            else
            {
                PeopleLists.Remove(_settings.PeopleLists, name, people);
            }

            KeepPeopleLists(ShownPeopleList);
            DiagnosticsHub.Record("people-list", on ? "People put on a list." : "People taken off a list.", new { name, people });
            return true;
        }

        public bool RenamePeopleList(string name, string newName)
        {
            if (PeopleLists.Rename(_settings.PeopleLists, name, newName) == false)
            {
                Announcer.Announce("There is a list with that name already.", AnnouncementPriority.Assertive);
                return false;
            }

            if (_settings.FriendNoticeList == name)
            {
                _settings.FriendNoticeList = PeopleLists.CleanName(newName);
            }

            if (_settings.TeleportAcceptList == name)
            {
                _settings.TeleportAcceptList = PeopleLists.CleanName(newName);
            }

            if (_settings.PeopleListColors.Remove(name, out var color))
            {
                _settings.PeopleListColors[PeopleLists.CleanName(newName)] = color;
            }

            KeepPeopleLists(ShownPeopleList == name ? PeopleLists.CleanName(newName) : ShownPeopleList);
            return true;
        }

        /// <summary>The only list whose people are announced when they come online or go; null for everyone.</summary>
        public string? FriendNoticeList
        {
            get => _settings.PeopleLists.ContainsKey(_settings.FriendNoticeList) ? _settings.FriendNoticeList : null;
            set
            {
                _settings.FriendNoticeList = value ?? string.Empty;
                _settings.Save();
                Announcer.Announce(
                    value is null ? "You are told about all friends." : $"You are only told when people on the list {value} come online or go offline.",
                    AnnouncementPriority.Polite);
            }
        }

        /// <summary>The list whose people take the user along with a teleport offer, without a question; null for none.</summary>
        public string? TeleportAcceptList
        {
            get => _settings.PeopleLists.ContainsKey(_settings.TeleportAcceptList) ? _settings.TeleportAcceptList : null;
            set
            {
                _settings.TeleportAcceptList = value ?? string.Empty;
                _settings.Save();
                Announcer.Announce(
                    value is null ? "You are asked about every teleport offer." : $"Teleport offers from people on the list {value} are accepted at once.",
                    AnnouncementPriority.Polite);
            }
        }

        /// <summary>
        /// Goes along with an offer from someone on the chosen list. Not to a place that needs a higher maturity preference, nor
        /// in Do Not Disturb: those are asked about as ever.
        /// </summary>
        private bool GoesAlong(TeleportMessageEvent offer)
        {
            if (TeleportAcceptList is not { } list || IsOnPeopleList(list, offer.SenderId) == false
                || offer.Godlike || offer.RequiresMaturityIncrease || IsDoNotDisturb || IsTeleporting)
            {
                return false;
            }

            var text = $"Going to {offer.SenderName}, who offered you a teleport and is on your list {list}.";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Assertive);
            DiagnosticsHub.Record("people-list", "Teleport offer accepted for a list.", new { list, offer.SenderId });
            _ = AcceptTeleportOfferAsync(offer);
            return true;
        }

        /// <summary>The colour of a list, one of <see cref="PersonLabel.Colors"/>; empty for none.</summary>
        public string PeopleListColor(string name) => _settings.PeopleListColors.GetValueOrDefault(name) ?? string.Empty;

        /// <summary>Colours the people of a list on name tags, the map, in chat and in lists. A colour given to one person goes before it.</summary>
        public void SetPeopleListColor(string name, string color)
        {
            if (_settings.PeopleLists.ContainsKey(name) == false)
            {
                return;
            }

            if (color.Length == 0)
            {
                _settings.PeopleListColors.Remove(name);
            }
            else
            {
                _settings.PeopleListColors[name] = color;
            }

            KeepPeopleLists(ShownPeopleList);
            DiagnosticsHub.Record("people-list", "Colour of a list changed.", new { name, color });
        }

        /// <summary>The people themselves stay friends.</summary>
        public void DeletePeopleList(string name)
        {
            _settings.PeopleLists.Remove(name);
            _settings.PeopleListColors.Remove(name);
            if (_settings.FriendNoticeList == name)
            {
                _settings.FriendNoticeList = string.Empty;
            }

            if (_settings.TeleportAcceptList == name)
            {
                _settings.TeleportAcceptList = string.Empty;
            }

            KeepPeopleLists(ShownPeopleList == name ? null : ShownPeopleList);
        }

        private void KeepPeopleLists(string? shown)
        {
            _settings.Save();
            var online = _friendListIndex == 1;
            var colorsBefore = _listColors;
            LoadPeopleLists();
            if (_listColors.Count != colorsBefore.Count || _listColors.Except(colorsBefore).Any())
            {
                RefreshPersonColors();
            }

            _friendListIndex = shown is null ? (online ? 1 : 0) : Math.Max(0, Array.IndexOf(_friendListChoices, shown));
            OnPropertyChanged(nameof(FriendListIndex));
            ApplyFriendList();
        }

        private void LoadPeopleLists()
        {
            _listColors = PeopleLists.ColorsOfPeople(_settings.PeopleLists, _settings.PeopleListColors);
            _friendListChoices = [EveryFriend, FriendsOnline, .. PeopleListNames];
            OnPropertyChanged(nameof(FriendListChoices));
        }

        private void ApplyFriendList()
        {
            FriendFilter.Also = _friendListIndex switch
            {
                0 => null,
                1 => static friend => friend.Online,
                _ => friend => ShownPeopleList is { } name && IsOnPeopleList(name, friend.AgentId),
            };
            OnPropertyChanged(nameof(ShowsPeopleList));
        }
    }
}
