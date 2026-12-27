using System.Collections.Concurrent;

namespace LibFopSLop.Avalonia.Services;

public enum AssetRetryKind
{
    Shape,
    PbrMaterial,
    LegacyMaterial,
    SelfWearables,
    TerrainMaterials,
}

/// <param name="Owner">The object or avatar that waits for the asset.</param>
public readonly record struct AssetRetryKey(AssetRetryKind Kind, Guid Owner, Guid Asset);

/// <summary>
/// What could not be loaded and who lacks it. Objects ask for their shape and materials only when they change, so without
/// this list a download that failed once stayed missing until the next sign-in. Any thread may report.
/// </summary>
public sealed class AssetRetries
{
    private const int MaximumEntries = 16_384;

    // Longer than the asset services remember a failure (15 s), or the first try would get the old answer
    private static readonly TimeSpan[] s_delays = [TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)];

    /// <summary>From the fourth try on: an asset that the grid does not have costs one request in this time.</summary>
    public static readonly TimeSpan LongDelay = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<AssetRetryKey, Entry> _entries = new();
    private readonly TimeProvider _clock;
    private long _issued;
    private long _recovered;

    public AssetRetries(TimeProvider? clock = null) => _clock = clock ?? TrueTime.Provider;

    public int Count => _entries.Count;

    /// <summary>Diagnostics: how many of each kind wait, and for how many assets.</summary>
    public IReadOnlyDictionary<string, string> Kinds => _entries.Keys.GroupBy(static key => key.Kind)
        .ToDictionary(static group => group.Key.ToString(), static group => $"{group.Count()} for {group.Select(static key => key.Asset).Distinct().Count()} assets, such as {group.First().Asset}");

    public long Issued => Interlocked.Read(ref _issued);

    /// <summary>Assets that arrived after having failed.</summary>
    public long Recovered => Interlocked.Read(ref _recovered);

    public void Failed(AssetRetryKey key)
    {
        if (_entries.Count >= MaximumEntries && _entries.ContainsKey(key) == false)
        {
            return;
        }

        var now = _clock.GetTimestamp();
        _entries.AddOrUpdate(
            key,
            _ => new Entry(1, After(now, DelayAfter(1))),
            // Several faces or updates may report the same failure; only a try that was taken counts again
            (_, entry) => entry.Due == long.MaxValue ? new Entry(entry.Attempts + 1, After(now, DelayAfter(entry.Attempts + 1))) : entry);
    }

    public void Arrived(AssetRetryKey key)
    {
        if (_entries.IsEmpty == false && _entries.TryRemove(key, out _))
        {
            Interlocked.Increment(ref _recovered);
        }
    }

    /// <summary>Nobody needs it any more.</summary>
    public void Forget(AssetRetryKey key) => _entries.TryRemove(key, out _);

    public void Schedule(AssetRetryKey key, TimeSpan delay) => _entries[key] = new Entry(0, After(_clock.GetTimestamp(), delay));

    /// <summary>What to ask for now. Each is out until <see cref="Failed"/>, <see cref="Arrived"/> or <see cref="Forget"/>.</summary>
    public IReadOnlyList<AssetRetryKey> TakeDue(int maximum)
    {
        if (_entries.IsEmpty)
        {
            return [];
        }

        var now = _clock.GetTimestamp();
        List<AssetRetryKey>? due = null;
        foreach (var (key, entry) in _entries)
        {
            if (entry.Due > now || _entries.TryUpdate(key, entry with { Due = long.MaxValue }, entry) == false)
            {
                continue;
            }

            (due ??= []).Add(key);
            if (due.Count >= maximum)
            {
                break;
            }
        }

        Interlocked.Add(ref _issued, due?.Count ?? 0);
        return due ?? [];
    }

    /// <summary>The network is back: the tries made without it do not count.</summary>
    public void StartOver()
    {
        var now = _clock.GetTimestamp();
        foreach (var (key, entry) in _entries)
        {
            if (entry.Due != long.MaxValue)
            {
                _entries.TryUpdate(key, new Entry(0, now), entry);
            }
        }
    }

    /// <summary>The scene is gone. The own outfit is not part of it: it stays the same in the next region.</summary>
    public void ClearScene()
    {
        foreach (var key in _entries.Keys)
        {
            if (key.Kind != AssetRetryKind.SelfWearables)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    internal static TimeSpan DelayAfter(int attempts) => attempts <= s_delays.Length ? s_delays[Math.Max(0, attempts - 1)] : LongDelay;

    private long After(long now, TimeSpan delay) => now + (long)(delay.TotalSeconds * _clock.TimestampFrequency);

    private readonly record struct Entry(int Attempts, long Due);
}
