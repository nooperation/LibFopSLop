using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// What is needed to get neighbours back that the limit closed. While their simulators count the agent as present they
    /// neither repeat the handshake on a new circuit nor, once they were offered the object cache, mention again the objects
    /// they told of before. Closed and opened again after a short while, such a region stayed empty, also for an agent that
    /// went there meanwhile. Of the objects only the local ids are kept.
    /// </summary>
    internal sealed partial class ClientSession
    {
        // A region that did forget the agent sends its handshake and its objects by itself within this time
        private static readonly TimeSpan s_forgottenRegionDelay = TimeSpan.FromSeconds(4);
        private readonly Dictionary<ulong, ForgottenRegion> _forgottenRegions = [];

        private sealed record ClosedByLimit(ulong Region, SimRegionHandshake? Handshake, bool HadOfferedObjectCache);

        private sealed class ForgottenRegion
        {
            public HashSet<uint> LocalIds { get; } = [];
            public ClosedByLimit? Closed { get; set; }
            public TimeSpan? AskAt { get; set; }
            // The ids stay: closed again before all answers came, the region is asked for the rest once more
            public bool IsAsked { get; set; }
        }

        private void RememberForgotten(ClosedByLimit[] closed, IEnumerable<(ulong Region, uint LocalId)> dropped)
        {
            foreach (var region in closed)
            {
                // Also when it is open again already: the new circuit hears no handshake either
                if (region.Handshake is not null)
                {
                    Forgotten(region.Region).Closed = region;
                }
            }

            foreach (var (region, localId) in dropped)
            {
                Forgotten(region).LocalIds.Add(localId);
            }

            ForgottenRegion Forgotten(ulong region)
            {
                if (_forgottenRegions.TryGetValue(region, out var forgotten) == false)
                {
                    _forgottenRegions[region] = forgotten = new ForgottenRegion();
                }

                forgotten.AskAt = null;
                forgotten.IsAsked = false;
                return forgotten;
            }
        }

        private void TickForgottenRegions(TimeSpan now)
        {
            // Without neighbours the rest of the agent's own region is not wanted either: it is asked for once they are
            if (_forgottenRegions.Count == 0 || _maximumNeighborRegions <= 0 || _login is not { } login || _ready == false)
            {
                return;
            }

            foreach (var (region, forgotten) in _forgottenRegions.ToArray())
            {
                var link = _neighbors.GetValueOrDefault(region);
                if (region != login.RegionHandle && link is not { IsAnswered: true })
                {
                    forgotten.AskAt = null;
                    forgotten.IsAsked = false;
                    if (link is null && _pendingNeighbors.ContainsKey(region) == false && RegionGridDistance(region, login.RegionHandle) > 1)
                    {
                        // Out of reach its simulator lets go of the agent, and tells everything on a return
                        _forgottenRegions.Remove(region);
                    }

                    continue;
                }

                forgotten.AskAt ??= now + s_forgottenRegionDelay;
                if (forgotten.IsAsked || now < forgotten.AskAt)
                {
                    continue;
                }

                forgotten.IsAsked = true;
                if (region != login.RegionHandle && forgotten.Closed is { Handshake: { } handshake } closed)
                {
                    link?.ResumeAfter(handshake, closed.HadOfferedObjectCache);
                }

                Objects.RequestUnknown(region, forgotten.LocalIds);
            }
        }
    }
}
