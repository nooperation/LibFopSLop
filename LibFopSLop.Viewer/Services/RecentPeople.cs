namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A resident there was something to do with, when last and what it was.</summary>
    public sealed record RecentPerson(Guid AgentId, string Name, DateTimeOffset When, string What)
    {
        public string Describe(DateTimeOffset now)
        {
            var age = now - When;
            var ago = age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : $"{(int)age.TotalHours} h ago";
            return $"{What}, {ago}";
        }
    }

    /// <summary>
    /// Who spoke or was written to since signing in (LLRecentPeople, llrecentpeople.cpp; not saved there either). One entry
    /// per resident, the newest. UI thread only.
    /// </summary>
    public sealed class RecentPeople
    {
        public const int Largest = 300;
        private readonly Dictionary<Guid, RecentPerson> _people = [];

        public void Add(Guid agentId, string name, DateTimeOffset when, string what)
        {
            if (agentId == Guid.Empty)
            {
                return;
            }

            _people[agentId] = new RecentPerson(agentId, name, when, what);
            if (_people.Count > Largest)
            {
                _people.Remove(_people.Values.MinBy(static person => person.When)!.AgentId);
            }
        }

        public DateTimeOffset? When(Guid agentId) => _people.TryGetValue(agentId, out var person) ? person.When : null;

        /// <summary>Newest first.</summary>
        public IReadOnlyList<RecentPerson> List() => _people.Values.OrderByDescending(static person => person.When).ToArray();

        public void Clear() => _people.Clear();
    }
}
