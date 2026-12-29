using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public enum RegionState
    {
        /// <summary>Not asked yet, or the grid did not answer.</summary>
        Unknown,
        Online,
        Offline,
    }

    /// <summary>A region that is watched. <paramref name="Since"/> is when the viewer first saw it in this state.</summary>
    public sealed record WatchedRegion(string Name, RegionState State, DateTimeOffset Since, MapRegion? Region);

    /// <summary>
    /// The regions the user wants to hear about when they go down or come back. The world map says so in its access field
    /// (SIM_ACCESS_DOWN, indra_constants.h:165; LLSimInfo::isDown, llworldmap.h:118). UI thread only.
    /// </summary>
    public sealed class RegionWatch
    {
        public const int Largest = 20;
        public const byte AccessDown = 254;
        private readonly List<WatchedRegion> _regions = [];

        public IReadOnlyList<WatchedRegion> Regions => _regions;

        public static RegionState StateOf(MapRegion region) => region.Access == AccessDown ? RegionState.Offline : RegionState.Online;

        public bool Contains(string name) => IndexOf(name) >= 0;

        public bool Add(string name, DateTimeOffset now)
        {
            name = name.Trim();
            if (name.Length == 0 || _regions.Count >= Largest || Contains(name))
            {
                return false;
            }

            _regions.Add(new WatchedRegion(name, RegionState.Unknown, now, null));
            return true;
        }

        public bool Remove(string name)
        {
            var index = IndexOf(name);
            if (index < 0)
            {
                return false;
            }

            _regions.RemoveAt(index);
            return true;
        }

        /// <summary>
        /// Takes what the map says. True when the region went down or came back, which is worth telling; the first answer is
        /// not.
        /// </summary>
        public bool Report(string name, MapRegion region, DateTimeOffset now)
        {
            var index = IndexOf(name);
            if (index < 0)
            {
                return false;
            }

            var before = _regions[index];
            var state = StateOf(region);
            _regions[index] = before with { Name = region.Name, State = state, Since = state == before.State ? before.Since : now, Region = region };
            return before.State != RegionState.Unknown && before.State != state;
        }

        /// <summary>After signing out nothing is known; what changes until the next answer is not reported.</summary>
        public void Forget(DateTimeOffset now)
        {
            for (var index = 0; index < _regions.Count; index++)
            {
                _regions[index] = _regions[index] with { State = RegionState.Unknown, Since = now, Region = null };
            }
        }

        private int IndexOf(string name) => _regions.FindIndex(region => string.Equals(region.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
