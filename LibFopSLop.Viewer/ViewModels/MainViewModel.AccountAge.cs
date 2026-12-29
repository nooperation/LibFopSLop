using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The age of the accounts nearby, and a line in nearby chat about new ones. The date comes with the profile that the
    /// list loads for the picture anyway; only the line about new accounts and the order by age read more profiles.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int SortByAccountAge = 4;
        private const int MostAccountDates = 5000;
        private static readonly TimeSpan s_betweenAccountReads = TimeSpan.FromMilliseconds(250);

        // Null for somebody whose profile hides it or could not be read
        private readonly Dictionary<Guid, DateOnly?> _accountDates = [];
        private readonly HashSet<Guid> _newAccountsTold = [];
        private bool _isReadingAccountDates;

        /// <summary>For the nearby list; empty when it is not known or RLV hides who that is.</summary>
        public string AccountAgeText(Guid agentId)
        {
            return _accountDates.TryGetValue(agentId, out var since) && since is { } day && RlvHidesName(agentId) == false
                ? AccountAge.Text(day, DateOnly.FromDateTime(TrueTime.UtcNow.UtcDateTime))
                : string.Empty;
        }

        internal void NoteAccountDate(Guid agentId, DateOnly? since)
        {
            if (_accountDates.Count >= MostAccountDates)
            {
                _accountDates.Clear();
            }

            _accountDates[agentId] = since;
            if (_avatarMap.TryGetValue(agentId, out var avatar))
            {
                avatar.RefreshAccountAge();
            }
        }

        internal void NoteAccountDate(AgentProfileDocument profile) => NoteAccountDate(profile.AgentId, AccountAge.Since(profile.MemberSince, profile.HideAge));

        private void ResetAccountAges()
        {
            _accountDates.Clear();
            _newAccountsTold.Clear();
            _personCardProfiles.Clear();
        }

        /// <summary>Runs with the nearby list.</summary>
        private void UpdateAccountAges(ulong region)
        {
            if (RlvHidesNearby)
            {
                return;
            }

            if (_settings.NewAccountDays > 0)
            {
                TellAboutNewAccounts(region);
            }

            if (_isReadingAccountDates == false && (_settings.NewAccountDays > 0 || _settings.NearbySort == SortByAccountAge))
            {
                _ = ReadAccountDatesAsync();
            }
        }

        private void TellAboutNewAccounts(ulong region)
        {
            var today = DateOnly.FromDateTime(TrueTime.UtcNow.UtcDateTime);
            foreach (var avatar in _avatarMap.Values)
            {
                if (avatar.RegionHandle != region || avatar.AgentId == _selfId || avatar.Name.Length == 0 || avatar.IsFriend || RlvHidesName(avatar.AgentId)
                    || _accountDates.TryGetValue(avatar.AgentId, out var since) == false || since is not { } day
                    || AccountAge.Days(day, today) >= _settings.NewAccountDays || _newAccountsTold.Add(avatar.AgentId) == false)
                {
                    continue;
                }

                AddSystemMessage($"{avatar.FormattedName} is new in Second Life: the account is {AccountAge.Text(day, today)} old.", ChatMessageKind.System);
                DiagnosticsHub.Record("account-age", "New account nearby.", new { avatar.AgentId, since = day.ToString("O") });
            }
        }

        /// <summary>One profile after the other, so that a full region does not become a burst of requests.</summary>
        private async Task ReadAccountDatesAsync()
        {
            _isReadingAccountDates = true;
            var token = _sessionLifetime.Token;
            var read = 0;
            try
            {
                while (_session.Client is { } client
                    && _avatarMap.Values.FirstOrDefault(avatar => avatar.AgentId != _selfId && _accountDates.ContainsKey(avatar.AgentId) == false) is { } next)
                {
                    try
                    {
                        NoteAccountDate(await client.Avatar.GetAgentProfileAsync(next.AgentId, token).ConfigureAwait(true));
                    }
                    catch (Exception exception) when (exception is GridException or HttpRequestException or TimeoutException)
                    {
                        NoteAccountDate(next.AgentId, null);
                    }

                    read++;
                    await Task.Delay(s_betweenAccountReads, token).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
                // Signed out, or between two regions; the next update of the list goes on.
            }
            finally
            {
                _isReadingAccountDates = false;
            }

            if (read > 0)
            {
                DiagnosticsHub.Record("account-age", "Account dates read.", new { read, known = _accountDates.Count(entry => entry.Value is not null) });
                if (_settings.NearbySort == SortByAccountAge)
                {
                    SortNearbyAvatars();
                    RebuildNearbyFilteredCollections();
                }
            }
        }
    }
}
