using System.Diagnostics;

namespace LibFopSLop.Protocol;

/// <summary>
/// The time to use for everything but file times. It follows the clock of this computer as long as that is right, by what the grid
/// says at sign-in. When it is wrong, or is set while the viewer runs, this one goes on evenly, so nothing waits for hours or comes
/// all at once.
/// </summary>
public static class TrueTime
{
    private static readonly SteadyClock s_clock = new(
        static () => DateTimeOffset.UtcNow + PretendedShift,
        static () => Stopwatch.GetElapsedTime(0),
        // Elsewhere the counter stands still while the computer sleeps
        OperatingSystem.IsWindows());

    /// <summary>For tests: how far the clock of this computer is to seem off.</summary>
    public static TimeSpan PretendedShift { get; set; }

    public static DateTimeOffset UtcNow => s_clock.UtcNow;

    public static DateTimeOffset Now => s_clock.UtcNow.ToLocalTime();

    /// <summary>What the clock of this computer says.</summary>
    public static DateTimeOffset ComputerUtcNow => DateTimeOffset.UtcNow + PretendedShift;

    /// <summary>For what takes its time from a provider.</summary>
    public static TimeProvider Provider { get; } = new TrueTimeProvider();

    /// <summary>What the grid says about the clock of this computer.</summary>
    /// <param name="offset">How far the grid's clock is ahead.</param>
    public static void Learn(TimeSpan offset) => s_clock.Learn(offset);

    private sealed class TrueTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}

/// <param name="computer">The clock of the computer, which somebody may set.</param>
/// <param name="steady">A counter nobody sets.</param>
/// <param name="countsSleep">Whether the counter goes on while the computer sleeps.</param>
internal sealed class SteadyClock(Func<DateTimeOffset> computer, Func<TimeSpan> steady, bool countsSleep)
{
    /// <summary>Below this the computer is right, and followed.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    // The two drift apart by some seconds a day
    private static readonly TimeSpan s_compareAgain = TimeSpan.FromMinutes(1);

    private State _state = new(computer(), steady(), IsVerified: false);

    public DateTimeOffset UtcNow
    {
        get
        {
            var state = Volatile.Read(ref _state);
            var counter = steady();
            var shown = computer();
            var counted = state.Time + (counter - state.Counter);
            var ahead = shown - counted;
            if (ahead.Duration() < Tolerance)
            {
                if (counter - state.Counter >= s_compareAgain)
                {
                    Interlocked.CompareExchange(ref _state, state with { Time = shown, Counter = counter }, state);
                }

                return shown;
            }

            if (state.IsVerified && (countsSleep || ahead < TimeSpan.Zero))
            {
                return counted;
            }

            // Nobody has said that the computer was right before, so it is now
            Interlocked.CompareExchange(ref _state, state with { Time = shown, Counter = counter }, state);
            return shown;
        }
    }

    public void Learn(TimeSpan offset)
    {
        var isRight = offset.Duration() < Tolerance;
        Volatile.Write(ref _state, new State(isRight ? computer() : computer() + offset, steady(), IsVerified: true));
    }

    private sealed record State(DateTimeOffset Time, TimeSpan Counter, bool IsVerified);
}
