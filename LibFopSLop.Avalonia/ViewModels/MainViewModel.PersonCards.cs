using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the card about a resident shows (<c>llinspectavatar.cpp</c>).</summary>
    public sealed record PersonCard(string Name, IReadOnlyList<string> Facts, string About, string Note, Guid ImageId);

    public sealed partial class MainViewModel
    {
        private const int MostPersonCards = 200;
        private static readonly TimeSpan s_personCardAge = TimeSpan.FromMinutes(10);
        private readonly Dictionary<Guid, (AgentProfileDocument Profile, DateTime Read)> _personCardProfiles = [];

        /// <summary>Not for somebody whose name RLV hides.</summary>
        public bool MayShowPersonCard(Guid agentId) => _settings.ShowPersonCards && agentId != Guid.Empty && Client is not null && RlvHidesName(agentId) == false;

        /// <summary>The profile changed, for example the user's own note.</summary>
        public void ForgetPersonCard(Guid agentId) => _personCardProfiles.Remove(agentId);

        /// <summary>What is known at once, without asking the grid.</summary>
        public PersonCard StartPersonCard(Guid agentId, string name) => BuildPersonCard(agentId, name, null);

        /// <summary>Null when the profile cannot be read. Read profiles are kept for ten minutes.</summary>
        public async Task<PersonCard?> LoadPersonCardAsync(Guid agentId, string name)
        {
            if (Client is not { } client)
            {
                return null;
            }

            if (_personCardProfiles.TryGetValue(agentId, out var known) == false || TrueTime.UtcNow.UtcDateTime - known.Read > s_personCardAge)
            {
                try
                {
                    known = (await client.Avatar.GetAgentProfileAsync(agentId, _sessionLifetime.Token).ConfigureAwait(true), TrueTime.UtcNow.UtcDateTime);
                }
                catch (Exception error) when (error is GridException or HttpRequestException or TimeoutException or OperationCanceledException or InvalidOperationException)
                {
                    DiagnosticsHub.Record("person-card", "The profile could not be read.", new { agentId, error = error.Message });
                    return null;
                }

                if (_personCardProfiles.Count >= MostPersonCards)
                {
                    _personCardProfiles.Clear();
                }

                _personCardProfiles[agentId] = known;
                NoteAccountDate(known.Profile);
            }

            var card = BuildPersonCard(agentId, name, known.Profile);
            DiagnosticsHub.Record("person-card", "Card of a resident.", new { agentId, card.Facts, about = card.About.Length, note = card.Note.Length, card.ImageId });
            return card;
        }

        private PersonCard BuildPersonCard(Guid agentId, string name, AgentProfileDocument? profile)
        {
            var facts = new List<string>(4);
            var today = DateOnly.FromDateTime(TrueTime.UtcNow.UtcDateTime);
            if (profile is not null && AccountAge.Since(profile.MemberSince, profile.HideAge) is { } since)
            {
                facts.Add(PersonCardText.Age(since, today));
            }

            if (IsFriend(agentId))
            {
                var seen = LastSeenText(agentId);
                facts.Add(profile?.Online == true || (_friendMap.TryGetValue(agentId, out var friend) && friend.Online)
                    ? "Friend, online"
                    : seen.Length > 0 ? $"Friend, seen online {seen}" : "Friend");
            }

            if (_avatarMap.TryGetValue(agentId, out var avatar) && avatar.DistanceText.Length > 0 && RlvHidesNearby == false)
            {
                facts.Add($"{avatar.DistanceText} away");
            }

            var lists = PeopleListNames.Where(list => IsOnPeopleList(list, agentId)).ToArray();
            if (lists.Length > 0)
            {
                facts.Add($"On your list{(lists.Length == 1 ? string.Empty : "s")} {string.Join(", ", lists)}");
            }

            return new PersonCard(name, facts, PersonCardText.Shorten(profile?.SlAboutText, 240), PersonCardText.Shorten(profile?.Notes, 160), profile?.SlImageId ?? Guid.Empty);
        }
    }
}
