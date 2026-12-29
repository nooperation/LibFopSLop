namespace LibFopSLop.Avalonia.Controls;

/// <summary>Decides whether the 3D view starts again after the graphics card dropped out, or gives up because it keeps doing so.</summary>
internal sealed class GraphicsLosses
{
    public const int Most = 5;
    private static readonly TimeSpan s_span = TimeSpan.FromMinutes(10);
    private readonly Queue<long> _times = new();

    public int Total { get; private set; }

    /// <summary>Notes a loss at the given time in milliseconds; false when there were too many in a short time.</summary>
    public bool Note(long now)
    {
        Total++;
        while (_times.TryPeek(out var oldest) && now - oldest > s_span.TotalMilliseconds)
        {
            _times.Dequeue();
        }

        _times.Enqueue(now);
        return _times.Count <= Most;
    }

    /// <summary>The user asks to try again.</summary>
    public void Forgive() => _times.Clear();
}
