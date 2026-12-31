namespace LibFopSLop.Avalonia.Audio.Voice;

/// <summary>
/// Whether a phone takes part in the voice of those nearby. With the 3D world open it listens by itself, as one expects of a
/// world, and stops soon after nobody looks at it. Who joined by hand or has talked stays until they leave, also in text only
/// and behind other apps.
/// </summary>
internal sealed class NearbyVoicePresence
{
    /// <summary>A look at another app must not cost a new connection.</summary>
    public static readonly TimeSpan KeptBehind = TimeSpan.FromSeconds(30);

    private bool _hasLeft;
    private bool _isWorldOpen;
    private long? _behindSince;

    /// <summary>The user asked for it.</summary>
    public bool IsJoined { get; private set; }

    public void Join()
    {
        IsJoined = true;
        _hasLeft = false;
    }

    /// <summary>Also for the 3D world that is open now; the next one begins anew.</summary>
    public void Leave()
    {
        IsJoined = false;
        _hasLeft = true;
    }

    public void SetWorldOpen(bool isOpen)
    {
        if (_isWorldOpen != isOpen)
        {
            _isWorldOpen = isOpen;
            _hasLeft = false;
        }
    }

    /// <param name="now">Milliseconds of a clock that only goes on.</param>
    public void SetInFront(bool isInFront, long now) => _behindSince = isInFront ? null : _behindSince ?? now;

    /// <summary>Signed out: whoever signs in next has not asked for anything.</summary>
    public void Forget()
    {
        IsJoined = false;
        _hasLeft = false;
    }

    /// <param name="joinsInWorld">The user's setting.</param>
    public bool IsWanted(bool joinsInWorld, long now) =>
        IsJoined || (joinsInWorld && _isWorldOpen && _hasLeft == false && (_behindSince is not { } since || now - since < KeptBehind.TotalMilliseconds));
}
