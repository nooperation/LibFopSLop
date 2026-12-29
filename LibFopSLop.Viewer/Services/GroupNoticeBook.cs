using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A notice in the list of all groups.</summary>
    public sealed record GroupNoticeEntry(Guid GroupId, string GroupName, GroupNoticeSummary Notice)
    {
        public string Subject => Notice.Subject.Length == 0 ? "(no subject)" : Notice.Subject;

        public string Detail => $"{GroupName}, from {Notice.SenderName}, {Notice.SentAt.ToLocalTime():g}{(Notice.HasAttachment ? ", with an item" : string.Empty)}";

        public string AccessibleName => $"{Subject}, {Detail}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>The notices of several groups as one list, the newest first.</summary>
    public sealed class GroupNoticeBook
    {
        private readonly Dictionary<Guid, IReadOnlyList<GroupNoticeEntry>> _groups = [];

        /// <summary>How many groups have answered.</summary>
        public int Groups => _groups.Count;

        public int Count => _groups.Values.Sum(static notices => notices.Count);

        public bool Has(Guid groupId) => _groups.ContainsKey(groupId);

        public void Set(Guid groupId, string groupName, IReadOnlyList<GroupNoticeSummary> notices)
        {
            _groups[groupId] = [.. notices.Where(static notice => notice.Id != Guid.Empty).Select(notice => new GroupNoticeEntry(groupId, groupName, notice))];
        }

        public void Clear() => _groups.Clear();

        /// <param name="text">Words that must all be in the subject, the sender or the group.</param>
        /// <param name="since">Only notices from then on; null for all.</param>
        public IReadOnlyList<GroupNoticeEntry> Find(string text, DateTimeOffset? since)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return [.. _groups.Values
                .SelectMany(static notices => notices)
                .Where(entry => (since is null || entry.Notice.SentAt >= since) && words.All(word => Holds(entry, word)))
                .OrderByDescending(static entry => entry.Notice.SentAt)
                .ThenBy(static entry => entry.GroupName, StringComparer.CurrentCultureIgnoreCase)];
        }

        private static bool Holds(GroupNoticeEntry entry, string word)
        {
            return entry.Notice.Subject.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || entry.Notice.SenderName.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || entry.GroupName.Contains(word, StringComparison.CurrentCultureIgnoreCase);
        }
    }
}
