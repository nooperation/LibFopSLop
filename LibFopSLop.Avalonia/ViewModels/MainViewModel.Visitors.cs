using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Who was here since signing in (<see cref="VisitorLog"/>).</summary>
    public sealed partial class MainViewModel
    {
        private readonly VisitorLog _visitors = new();

        private void NoteVisitors(ulong region)
        {
            // What the nearby list may not show is not collected either
            if (RlvHidesNearby)
            {
                return;
            }

            _visitors.Look(
                DateTimeOffset.UtcNow,
                region,
                RegionName,
                _avatarMap.Values
                    .Where(avatar => avatar.RegionHandle == region && avatar.AgentId != _selfId)
                    .Select(static avatar => new VisitorLog.Person(avatar.AgentId, avatar.Name.Length > 0 ? avatar.FormattedName : string.Empty, avatar.Distance)));
        }

        /// <summary>Those here now first. Empty while RLV hides who is nearby; hidden names and places are left out.</summary>
        public IReadOnlyList<Visitor> ListVisitors()
        {
            if (RlvHidesNearby)
            {
                return [];
            }

            var hidesPlace = RlvHidesLocation;
            return [.. _visitors.List()
                .Where(visitor => RlvHidesName(visitor.AgentId) == false)
                .Select(visitor => visitor with { Name = visitor.Name.Length > 0 ? visitor.Name : "(name not known)", Region = hidesPlace ? string.Empty : visitor.Region })];
        }

        public void ClearVisitors() => _visitors.Clear();
    }
}
