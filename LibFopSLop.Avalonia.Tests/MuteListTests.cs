using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MuteListTests
{
    [Theory]
    [InlineData(0u, "everything blocked")]
    [InlineData(0xDu, "voice blocked")]
    [InlineData(0x3u, "particles and object sounds blocked")]
    [InlineData(0x8u, "text, voice and particles blocked")]
    [InlineData(0xFu, "nothing blocked")]
    public void ARowSaysWhichChannelsAreBlocked(uint flags, string expected)
    {
        Assert.Equal(expected, MuteEntryRow.DescribeChannels(flags));
    }

    [Fact]
    public void OnlyResidentsHaveChannels()
    {
        Assert.Equal("Object", new MuteEntryRow(new ObjectMuteEntry(Guid.NewGuid(), "Sign", ObjectMuteType.Object, 0)).Details);
        Assert.Equal("Resident · everything blocked", new MuteEntryRow(new ObjectMuteEntry(Guid.NewGuid(), "A B", ObjectMuteType.Agent, 0)).Details);
    }

    [Fact]
    public void TheListIsFilteredAndSorted()
    {
        ObjectMuteEntry[] entries =
        [
            new(Guid.NewGuid(), "zeta sign", ObjectMuteType.Object, 0),
            new(Guid.NewGuid(), "Beta", ObjectMuteType.Agent, 0),
            new(Guid.NewGuid(), "alpha", ObjectMuteType.Object, 0),
            new(Guid.Empty, "Noise", ObjectMuteType.ByName, 0),
        ];

        Assert.Equal(["alpha", "Beta", "Noise", "zeta sign"], MuteEntryRow.Arrange(entries, string.Empty, byKind: false).Select(row => row.Name));
        Assert.Equal(["Noise", "Beta", "alpha", "zeta sign"], MuteEntryRow.Arrange(entries, string.Empty, byKind: true).Select(row => row.Name));
        Assert.Equal(["Beta", "zeta sign"], MuteEntryRow.Arrange(entries, "  ET", byKind: false).Select(row => row.Name));
    }

    [Fact]
    public void ParticlesStopOnlyForEntriesThatCoverThem()
    {
        var blocked = Guid.NewGuid();
        var voiceOnly = Guid.NewGuid();
        var ids = MainViewModel.CollectParticleBlockedOwners(
        [
            new(blocked, "A", ObjectMuteType.Agent, 0),
            new(voiceOnly, "B", ObjectMuteType.Agent, ObjectMuteFlags.All & ~ObjectMuteFlags.DontMuteVoiceChat),
            new(Guid.NewGuid(), "C", ObjectMuteType.Object, 0),
            new(Guid.Empty, "D", ObjectMuteType.ByName, 0),
        ]);
        Assert.Equal([blocked], ids);
    }
}
