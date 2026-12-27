using System.Text.Json;
using System.Text.Json.Nodes;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Puts the changes of this viewer into the settings file as it is now. Two viewers, each with its own account, use one file,
/// and each would otherwise write back what it read at its start over what the other one has saved since.
/// </summary>
internal static class SettingsMerge
{
    /// <summary>What makes two entries of a list the same entry with other values. Other lists compare whole entries.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> EntryNames = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["savedAccounts"] = ["name"],
        ["lastSeats"] = ["accountId"],
        ["timers"] = ["due", "text"],
        ["groupTagPlaces"] = ["accountId", "regionName", "parcelName"],
        ["placeSettings"] = ["regionName", "parcelName"],
        ["pinnedChats"] = ["accountId", "targetId"],
        ["openChats"] = ["accountId", "targetId"],
        ["chatDrafts"] = ["accountId", "targetId"],
        ["timedBlocks"] = ["accountId", "agentId"],
        ["cameraViews"] = ["name"],
        ["cameraPaths"] = ["name"],
        ["unsavedChats"] = ["accountId", "targetId"],
        ["recentSearches"] = ["category", "text"],
        ["inventorySearches"] = ["name"],
        ["hiddenObjects"] = ["id"],
        ["musicStations"] = ["url"],
        ["silencedSounds"] = ["id", "source"],
        ["urlRules"] = ["pattern", "scope", "use"],
    };

    // Values that only make sense together or by their place
    private static readonly HashSet<string> s_whole = new(StringComparer.Ordinal) { "colorPaletteCustom", "worldLiteRestore" };

    /// <param name="known">What the file held when this viewer read or wrote it last.</param>
    /// <param name="mine">All settings of this viewer.</param>
    /// <param name="file">What the file holds now.</param>
    public static JsonObject Merge(JsonObject known, JsonObject mine, JsonObject file)
    {
        var merged = new JsonObject();
        foreach (var (name, value) in mine)
        {
            // A setting the file does not have comes from an older version of the viewer
            merged[name] = file.TryGetPropertyValue(name, out var saved)
                ? Pick(name, known.TryGetPropertyValue(name, out var before), before, value, saved)?.DeepClone()
                : value?.DeepClone();
        }

        return merged;
    }

    private static JsonNode? Pick(string name, bool isKnown, JsonNode? known, JsonNode? mine, JsonNode? file)
    {
        if (isKnown && JsonNode.DeepEquals(known, mine))
        {
            return file;
        }

        if (isKnown == false || JsonNode.DeepEquals(known, file) || s_whole.Contains(name))
        {
            return mine;
        }

        return (known, mine, file) switch
        {
            (JsonObject before, JsonObject own, JsonObject saved) => MergeEntries(name, before, own, saved),
            (JsonArray before, JsonArray own, JsonArray saved) => MergeList(EntryNames.GetValueOrDefault(name), before, own, saved),
            _ => mine,
        };
    }

    private static JsonObject MergeEntries(string name, JsonObject known, JsonObject mine, JsonObject file)
    {
        var merged = new JsonObject();
        foreach (var (key, value) in mine)
        {
            var isKnown = known.TryGetPropertyValue(key, out var before);
            if (file.TryGetPropertyValue(key, out var saved))
            {
                merged[key] = Pick($"{name}.{key}", isKnown, before, value, saved)?.DeepClone();
            }
            else if (isKnown == false || JsonNode.DeepEquals(before, value) == false)
            {
                merged[key] = value?.DeepClone();
            }
        }

        foreach (var (key, value) in file)
        {
            if (mine.ContainsKey(key) == false && known.ContainsKey(key) == false)
            {
                merged[key] = value?.DeepClone();
            }
        }

        return merged;
    }

    private static JsonArray MergeList(string[]? names, JsonArray known, JsonArray mine, JsonArray file)
    {
        var before = ByKey(known);
        var saved = ByKey(file);
        var own = ByKey(mine);
        var merged = new JsonArray();
        foreach (var entry in mine)
        {
            var key = KeyOf(entry);
            if (before.TryGetValue(key, out var old) && JsonNode.DeepEquals(old, entry))
            {
                // Untouched here: as the other one left it, which may be not at all
                if (saved.TryGetValue(key, out var current))
                {
                    merged.Add(current?.DeepClone());
                }
            }
            else
            {
                merged.Add(entry?.DeepClone());
            }
        }

        foreach (var entry in file)
        {
            var key = KeyOf(entry);
            if (before.ContainsKey(key) == false && own.ContainsKey(key) == false)
            {
                merged.Add(entry?.DeepClone());
            }
        }

        return merged;

        Dictionary<string, JsonNode?> ByKey(JsonArray list)
        {
            var entries = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var entry in list)
            {
                entries.TryAdd(KeyOf(entry), entry);
            }

            return entries;
        }

        string KeyOf(JsonNode? entry)
        {
            return names is not null && entry is JsonObject fields
                ? JsonSerializer.Serialize(names.Select(name => fields.TryGetPropertyValue(name, out var value) ? value?.ToJsonString() : null))
                : entry?.ToJsonString() ?? "null";
        }
    }
}
