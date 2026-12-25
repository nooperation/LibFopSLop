using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        // More at once than this becomes one line with a count
        private const int NamedArrivals = 5;
        private readonly ArrivalTracker _arrivals = new();
        private readonly Dictionary<Guid, string> _arrivalNames = [];

        /// <summary>
        /// Says in nearby chat who came into or left the watched range (Preferences, Chat). Runs with the nearby list.
        /// Nothing is said while RLV hides that list; a name RLV hides appears as its stand-in.
        /// </summary>
        private void UpdateArrivalAlerts(ulong region)
        {
            if (_settings.ArrivalAlertRange == ArrivalAlertRange.Off || RlvHidesNearby)
            {
                _arrivals.Reset();
                _arrivalNames.Clear();
                return;
            }

            // Someone whose name has not arrived yet is reported when it does
            var people = _avatarMap.Values
                .Where(avatar => avatar.AgentId != _selfId && avatar.Name.Length > 0)
                .Select(avatar => new ArrivalTracker.Person(avatar.AgentId, avatar.Distance, avatar.RegionHandle == region));
            var changes = _arrivals.Update(DateTimeOffset.UtcNow, _settings.ArrivalAlertRange, region, people);
            foreach (var avatar in _avatarMap.Values)
            {
                if (avatar.Name.Length > 0)
                {
                    _arrivalNames[avatar.AgentId] = avatar.FormattedName;
                }
            }

            var place = _settings.ArrivalAlertRange == ArrivalAlertRange.Region ? "the region" : "chat range";
            SayArrivals(changes.Where(change => change.Arrived).ToList(), $"entered {place}");
            if (_settings.ArrivalAlertDepartures == true)
            {
                SayArrivals(changes.Where(change => change.Arrived == false).ToList(), $"left {place}");
            }

            foreach (var id in _arrivalNames.Keys.Where(id => _avatarMap.ContainsKey(id) == false).ToArray())
            {
                _arrivalNames.Remove(id);
            }

            if (_settings.ArrivalAlertSound == true && changes.Any(change => change.Arrived) && IsDoNotDisturbOn() == false)
            {
                PlayUiSoundEvent(SoundIds.UiAlert, "arrivalAlert");
            }
        }

        private void SayArrivals(List<ArrivalTracker.Change> changes, string what)
        {
            if (changes.Count == 0)
            {
                return;
            }

            var names = changes.Take(NamedArrivals).Select(change => RlvNameFor(change.Id, _arrivalNames.GetValueOrDefault(change.Id, "Someone")));
            var more = changes.Count > NamedArrivals ? $" and {changes.Count - NamedArrivals} more" : string.Empty;
            AddSystemMessage($"{string.Join(", ", names)}{more} {what}.", ChatMessageKind.System);
            DiagnosticsHub.Record("arrival", "Arrival alert.", new { what, ids = changes.Select(change => change.Id).ToArray() });
        }
    }
}
