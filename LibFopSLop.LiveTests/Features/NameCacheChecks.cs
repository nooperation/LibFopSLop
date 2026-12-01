using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class NameCacheChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var agent = await owner.Names.ResolveAgentNameAsync(observer.Avatar.Id, token)
                .WaitAsync(TimeSpan.FromSeconds(25), token);
            var display = await owner.Names.GetAsync(observer.Avatar.Id, token).WaitAsync(TimeSpan.FromSeconds(25), token);

            // Directory rows carry group ids the name cache has never seen, so resolving them cross-checks both paths.
            var directory = await owner.Directory.FindGroupsAsync("Bad Coders", cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(25), token);
            var sample = directory.Take(3).ToArray();
            var matched = 0;
            var resolvedNames = new List<string>();
            if (sample.Length > 0)
            {
                var groups = await owner.Names.ResolveGroupNamesAsync(sample.Select(row => row.GroupId).ToArray(), token)
                    .WaitAsync(TimeSpan.FromSeconds(25), token);
                foreach (var group in groups)
                {
                    resolvedNames.Add(group.Name);
                    if (sample.Any(row => row.GroupId == group.GroupId && row.Name == group.Name) == true)
                    {
                        matched++;
                    }
                }
            }

            var cached = owner.Names.FindCachedAgentName(observer.Avatar.Id);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "name-cache",
                code = sample.Length > 0 && matched == sample.Length ? "NameCacheMatchedDirectory" : "NameCacheAnswered",
                agentId = observer.Avatar.Id,
                agentName = agent.FullName,
                agentFirst = agent.FirstName,
                agentLast = agent.LastName,
                displayName = display.DisplayName,
                username = display.Username,
                directoryGroups = directory.Count,
                sampledGroups = sample.Length,
                matchedGroups = matched,
                resolvedNames,
                cachedAgentName = cached?.FullName,
            }));
        }
    }
}
