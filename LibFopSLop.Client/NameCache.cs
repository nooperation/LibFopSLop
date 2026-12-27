using System.Collections.Concurrent;
using System.Text.Json;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The names of residents and groups that were met, kept in a file between sessions (LLCacheName and LLAvatarNameCache,
    /// loadNameCache and saveNameCache in llappviewer.cpp:5197). Names of the old kind count for a week, as there. A display name
    /// counts for as long as the grid says; after that it is only something to show until the grid has answered.
    /// </summary>
    internal sealed class NameCache(TimeProvider time, string? path = null)
    {
        private const int MostEntries = 20_000;
        private static readonly TimeSpan s_lifetime = TimeSpan.FromDays(7);

        private readonly ConcurrentDictionary<Guid, Entry<CachedAgentName>> _agents = new();
        private readonly ConcurrentDictionary<Guid, Entry<CachedGroupName>> _groups = new();
        private readonly ConcurrentDictionary<Guid, Entry<AvatarDisplayName>> _displayNames = new();

        /// <param name="At">When it came from the grid.</param>
        /// <param name="FreshUntil">When it has to be asked for again.</param>
        private sealed record Entry<T>(T Name, DateTimeOffset At, DateTimeOffset FreshUntil);

        public CachedAgentName? FindAgent(Guid id) => Find(_agents, id);

        public CachedGroupName? FindGroup(Guid id) => Find(_groups, id);

        /// <param name="evenOld">Also a name that may have changed since.</param>
        public AvatarDisplayName? FindDisplayName(Guid id, bool evenOld = false)
        {
            return _displayNames.TryGetValue(id, out var entry) && (evenOld || entry.FreshUntil > time.GetUtcNow()) ? entry.Name : null;
        }

        public int AgentCount => _agents.Count;

        public int GroupCount => _groups.Count;

        public int DisplayNameCount => _displayNames.Count;

        /// <summary>When the grid last told the name of a resident.</summary>
        public DateTimeOffset? HeardAt(Guid agentId) => _agents.TryGetValue(agentId, out var entry) ? entry.At : null;

        public void Add(CachedAgentName name) => _agents[name.AgentId] = New(name, s_lifetime);

        public void Add(CachedGroupName name) => _groups[name.GroupId] = New(name, s_lifetime);

        public void Add(AvatarDisplayName name, TimeSpan lifetime) => _displayNames[name.AgentId] = New(name, lifetime);

        /// <summary>Reads the file; one that is missing or damaged leaves the cache empty.</summary>
        public void Load()
        {
            if (Read() is { } file)
            {
                Take(file);
            }
        }

        /// <summary>Writes the names, together with those another viewer has written meanwhile.</summary>
        public void Save()
        {
            if (path is null || (_agents.IsEmpty && _groups.IsEmpty && _displayNames.IsEmpty))
            {
                return;
            }

            try
            {
                Load();
                var file = new CacheFile(
                    [.. Newest(_agents).Select(static entry => new StoredAgent(entry.Name.AgentId, entry.Name.FirstName, entry.Name.LastName, entry.At))],
                    [.. Newest(_groups).Select(static entry => new StoredGroup(entry.Name.GroupId, entry.Name.Name, entry.At))],
                    [.. Newest(_displayNames).Select(static entry => new StoredDisplayName(entry.Name.AgentId, entry.Name.Username, entry.Name.DisplayName, entry.Name.NextUpdate, entry.At, entry.FreshUntil))]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var next = $"{path}.{Guid.NewGuid():N}.tmp";
                DiskRoom.ThrowIfPretendedFull();
                File.WriteAllBytes(next, JsonSerializer.SerializeToUtf8Bytes(file));
                File.Move(next, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The names are asked for again next time
            }
        }

        private T? Find<T>(ConcurrentDictionary<Guid, Entry<T>> names, Guid id)
            where T : class
        {
            return names.TryGetValue(id, out var entry) && entry.FreshUntil > time.GetUtcNow() ? entry.Name : null;
        }

        private Entry<T> New<T>(T name, TimeSpan lifetime)
        {
            var now = time.GetUtcNow();
            return new Entry<T>(name, now, now + lifetime);
        }

        private CacheFile? Read()
        {
            try
            {
                return path is not null && File.Exists(path) ? JsonSerializer.Deserialize<CacheFile>(File.ReadAllBytes(path)) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        private void Take(CacheFile file)
        {
            var now = time.GetUtcNow();
            foreach (var agent in file.Agents ?? [])
            {
                Merge(_agents, agent.Id, new(new CachedAgentName(agent.Id, agent.First ?? string.Empty, agent.Last ?? string.Empty), agent.At, agent.At + s_lifetime));
            }

            foreach (var group in file.Groups ?? [])
            {
                Merge(_groups, group.Id, new(new CachedGroupName(group.Id, group.Name ?? string.Empty), group.At, group.At + s_lifetime));
            }

            foreach (var name in file.DisplayNames ?? [])
            {
                Merge(_displayNames, name.Id, new(new AvatarDisplayName(name.Id, name.Username ?? string.Empty, name.Name ?? string.Empty, name.NextUpdate), name.At, name.FreshUntil));
            }

            void Merge<T>(ConcurrentDictionary<Guid, Entry<T>> names, Guid id, Entry<T> stored)
            {
                // A time to come would keep the entry for good
                if (id != Guid.Empty && stored.At <= now && now - stored.At < s_lifetime)
                {
                    names.AddOrUpdate(id, stored, (_, known) => known.At >= stored.At ? known : stored);
                }
            }
        }

        /// <summary>Without the names the grid could not give, which come with question marks (exportFile, llcachename.cpp:425).</summary>
        private IEnumerable<Entry<T>> Newest<T>(ConcurrentDictionary<Guid, Entry<T>> names)
        {
            var oldest = time.GetUtcNow() - s_lifetime;
            return names.Values
                .Where(entry => entry.At > oldest && IsUsable(entry.Name))
                .OrderByDescending(static entry => entry.At)
                .Take(MostEntries);
        }

        private static bool IsUsable<T>(T name) => name switch
        {
            CachedAgentName agent => agent.FirstName.Length > 0 && agent.FirstName.Contains('?') == false,
            CachedGroupName group => group.Name.Length > 0 && group.Name.Contains('?') == false,
            AvatarDisplayName display => display.DisplayName.Length > 0,
            _ => false,
        };

        private sealed record StoredAgent(Guid Id, string? First, string? Last, DateTimeOffset At);

        private sealed record StoredGroup(Guid Id, string? Name, DateTimeOffset At);

        private sealed record StoredDisplayName(Guid Id, string? Username, string? Name, DateTimeOffset? NextUpdate, DateTimeOffset At, DateTimeOffset FreshUntil);

        private sealed record CacheFile(IReadOnlyList<StoredAgent>? Agents, IReadOnlyList<StoredGroup>? Groups, IReadOnlyList<StoredDisplayName>? DisplayNames);
    }
}
