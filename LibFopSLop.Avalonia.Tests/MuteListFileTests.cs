using System.Text;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MuteListFileTests
{
    private static readonly Guid s_self = Guid.NewGuid();

    [Fact]
    public void ReadsBackWhatItWrote()
    {
        ObjectMuteEntry[] list =
        [
            new(Guid.Empty, "Spam | sender", ObjectMuteType.ByName, 0),
            new(Guid.NewGuid(), "Some Résident", ObjectMuteType.Agent, ObjectMuteFlags.DontMuteVoiceChat),
            new(Guid.NewGuid(), "Noisy box", ObjectMuteType.Object, 0),
        ];

        var read = MuteListFile.Read(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(MuteListFile.Write(list))).ToArray());

        Assert.Equal(list.OrderBy(static entry => entry.Name), read.OrderBy(static entry => entry.Name));
    }

    [Fact]
    public void PassesOverWhatIsNoEntry()
    {
        var id = Guid.NewGuid();
        var text = $"hello\n1 {id} Good One|0\r\n1 {Guid.Empty} Nobody|0\n9 {id} Odd kind|0\n1 {id} Odd flags|4096\n0 {id} Name with id|\n";

        Assert.Equal([new ObjectMuteEntry(id, "Good One", ObjectMuteType.Agent, 0)], MuteListFile.Read(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void AddsOnlyWhatIsNewAndAllowed()
    {
        var listed = new ObjectMuteEntry(Guid.NewGuid(), "Listed One", ObjectMuteType.Agent, 0);
        var fresh = new ObjectMuteEntry(Guid.NewGuid(), "Fresh One", ObjectMuteType.Agent, ObjectMuteFlags.DontMuteTextChat);
        var byName = new ObjectMuteEntry(Guid.Empty, "Box", ObjectMuteType.ByName, 0);
        ObjectMuteEntry[] file =
        [
            listed with { Flags = ObjectMuteFlags.DontMuteVoiceChat },
            fresh,
            fresh,
            byName,
            new(s_self, "Me Myself", ObjectMuteType.Agent, 0),
            new(Guid.NewGuid(), "Somebody Linden", ObjectMuteType.Agent, 0),
            new(Guid.NewGuid(), "Blocks Nothing", ObjectMuteType.Agent, ObjectMuteFlags.All),
        ];

        var (add, known, refused) = MutesViewModel.PlanFile(file, [listed], s_self);

        Assert.Equal([fresh, byName], add);
        Assert.Equal((2, 2), (known, refused));
    }
}
