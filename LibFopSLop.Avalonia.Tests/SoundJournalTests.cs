using System.Numerics;
using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SoundJournalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
    private readonly SoundJournal _journal = new();

    private SoundJournal.Entry Hear(Guid source, Guid sound, int second = 0)
    {
        return _journal.Hear(source, sound, Guid.Empty, 1, Vector3.One, loops: false, Now.AddSeconds(second));
    }

    [Fact]
    public void ARepeatedSoundIsOneEntryThatKeepsItsPlace()
    {
        var (bell, door, sound) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Hear(bell, sound);
        Hear(door, sound, 1);
        var again = Hear(bell, sound, 2);

        Assert.Equal([door, bell], _journal.Entries.Select(static entry => entry.SourceId));
        Assert.Equal((2, Now.AddSeconds(2)), (again.Times, again.LastHeard));
    }

    [Fact]
    public void TheListForgetsWhatWasSilentTheLongest()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var sound = Guid.NewGuid();
        Hear(first, sound);
        Hear(second, sound, 1);
        for (var index = 2; index < SoundJournal.Capacity; index++)
        {
            Hear(Guid.NewGuid(), sound, index);
        }

        Hear(first, sound, 500);
        Hear(Guid.NewGuid(), sound, 501);

        Assert.Equal(SoundJournal.Capacity, _journal.Count);
        Assert.Contains(_journal.Entries, entry => entry.SourceId == first);
        Assert.DoesNotContain(_journal.Entries, entry => entry.SourceId == second);
    }
}
