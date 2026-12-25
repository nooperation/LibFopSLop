using System;
using System.Collections.Generic;
using System.Linq;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the arrival alerts watch (<see cref="ViewerSettings.ArrivalAlertRange"/>).</summary>
    public enum ArrivalAlertRange
    {
        Off,
        ChatRange,
        Region,
    }

    /// <summary>
    /// Follows who is within chat range or in the region and reports each person coming and going once. People who are
    /// there when watching starts, or in the first seconds after a region change, are not reported.
    /// </summary>
    public sealed class ArrivalTracker
    {
        // Normal chat carries 20 m; leaving takes a little more, so someone standing at the edge is not reported repeatedly
        private const double EnterMetres = 20;
        private const double LeaveMetres = 24;
        private static readonly TimeSpan s_settling = TimeSpan.FromSeconds(15);

        private readonly HashSet<Guid> _present = [];
        private readonly HashSet<Guid> _seen = [];
        private ArrivalAlertRange _range;
        private ulong _region;
        private DateTimeOffset _settledAt;

        public readonly record struct Person(Guid Id, double? Distance, bool InRegion);

        public readonly record struct Change(Guid Id, bool Arrived);

        public IReadOnlyList<Change> Update(DateTimeOffset now, ArrivalAlertRange range, ulong region, IEnumerable<Person> people)
        {
            ArgumentNullException.ThrowIfNull(people);
            if (range == ArrivalAlertRange.Off || region == 0)
            {
                Reset();
                return [];
            }

            if (range != _range || region != _region)
            {
                _present.Clear();
                _range = range;
                _region = region;
                _settledAt = now + s_settling;
            }

            var changes = new List<Change>();
            var settled = now >= _settledAt;
            _seen.Clear();
            foreach (var person in people)
            {
                var known = _present.Contains(person.Id);
                var inside = range == ArrivalAlertRange.Region
                    ? person.InRegion
                    : person.Distance is { } distance && distance <= (known ? LeaveMetres : EnterMetres);
                if (inside == false)
                {
                    continue;
                }

                _seen.Add(person.Id);
                if (known == false)
                {
                    _present.Add(person.Id);
                    if (settled)
                    {
                        changes.Add(new Change(person.Id, true));
                    }
                }
            }

            foreach (var gone in _present.Where(id => _seen.Contains(id) == false).ToArray())
            {
                _present.Remove(gone);
                if (settled)
                {
                    changes.Add(new Change(gone, false));
                }
            }

            return changes;
        }

        public void Reset()
        {
            _present.Clear();
            _range = ArrivalAlertRange.Off;
            _region = 0;
        }
    }
}
