namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// Decides when the pictures of the fixed reflection probes are taken again because the scene around them changed. A picture taken
/// while a place still loads shows half of it. The official viewer takes them round robin without end
/// (llreflectionmapmanager.cpp:332-516); here a new round needs a change, and waits for the loading to pause.
/// </summary>
internal sealed class ProbeRounds
{
    private const long Quiet = 2_000;
    private const long Shortest = 10_000;
    private const long Longest = 60_000;
    private (long Cells, long TextureBytes) _seen;
    private long _changedAt;
    private long _startedAt;
    private bool _isStale;

    public long Round { get; private set; }

    /// <summary>Called for every frame that could take pictures; <paramref name="busy"/> while a round is still being taken.</summary>
    public long Update(long now, long cells, long textureBytes, bool busy)
    {
        if (_seen != (cells, textureBytes))
        {
            _seen = (cells, textureBytes);
            _changedAt = now;
            _isStale = true;
        }

        var isPaused = busy == false && now - _changedAt >= Quiet && now - _startedAt >= Shortest;
        if (_isStale && (isPaused || now - _startedAt >= Longest))
        {
            _isStale = false;
            _startedAt = now;
            Round++;
        }

        return Round;
    }

    /// <summary>The graphics card was started anew: the next pause is enough, however short ago the last round was.</summary>
    public void Restart(long now)
    {
        _startedAt = now - Shortest;
        _changedAt = now;
        _isStale = true;
    }
}
