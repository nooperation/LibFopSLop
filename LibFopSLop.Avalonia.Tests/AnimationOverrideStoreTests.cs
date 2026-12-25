using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AnimationOverrideStoreTests
{
    [Fact]
    public void SetsSurviveTheFile()
    {
        var animation = new OverrideAnimation("walk", Guid.NewGuid(), Guid.NewGuid());
        var set = new AnimationOverrideSet { Name = "Mine", ReplaceSits = true, YieldToSeat = false };
        set.For(OverrideState.Walking).Steps.Add(new OverrideStep([animation, animation]));
        set.For(OverrideState.Walking).CycleSeconds = 12.5;
        set.For(OverrideState.Walking).Random = true;
        var store = new AnimationOverrideStore { Enabled = true };
        store.Add(set);

        var read = AnimationOverrideStore.Parse(store.Serialize());

        Assert.NotNull(read);
        Assert.True(read.Enabled);
        var again = read.Current();
        Assert.NotNull(again);
        Assert.Equal(("Mine", true, false), (again.Name, again.ReplaceSits, again.YieldToSeat));
        var walking = again.For(OverrideState.Walking);
        Assert.Equal((12.5, true), (walking.CycleSeconds, walking.Random));
        Assert.Equal([animation, animation], Assert.Single(walking.Steps).Animations);
    }

    [Fact]
    public void DamagedPartsAreLeftOut()
    {
        Assert.Null(AnimationOverrideStore.Parse("not json"));
        Assert.Null(AnimationOverrideStore.Parse("null"));

        var store = AnimationOverrideStore.Parse("""
            {"Selected":null,"Sets":[null,{"Name":""},{"Name":"A","States":{"Walking":null,"Standing":{"CycleSeconds":-4,"Steps":[
            null,{"Animations":[]},{"Animations":[null]},{"Animations":[{"Name":"x","AssetId":"00000000-0000-0000-0000-000000000000"}]},{"Animations":[{"Name":"ok","AssetId":"7a17b059-12b2-41b1-570a-186368b6aa6f"}]}]}}}]}
            """);

        Assert.NotNull(store);
        var set = Assert.Single(store.Sets);
        Assert.Same(set, store.Current());
        var standing = Assert.Single(set.States).Value;
        Assert.Equal(0, standing.CycleSeconds);
        Assert.Equal("ok", Assert.Single(standing.Steps).Name);
    }

    [Fact]
    public void ATakenNameGetsANumber()
    {
        var store = new AnimationOverrideStore();
        store.Add(new AnimationOverrideSet { Name = "A" });
        store.Add(new AnimationOverrideSet { Name = "a" });
        store.Add(new AnimationOverrideSet { Name = " " });

        Assert.Equal(["A", "a 2", "My animations"], store.Sets.Select(static set => set.Name));
        Assert.Equal("My animations", store.Current()?.Name);
    }

    [Fact]
    public void LinksGiveTheOrder()
    {
        var folder = new InventoryFolder(Guid.NewGuid(), Guid.NewGuid(), "Standing", -1, 1);
        InventoryItem Item(string name, int type) => new(Guid.NewGuid(), folder.Id, name, string.Empty, type, type, 0) { AssetId = Guid.NewGuid() };
        InventoryLink Link(string name, string order) => new(Guid.NewGuid(), folder.Id, name, order, Guid.NewGuid(), false, Item(name, 20), null);
        var contents = new InventoryContents(folder, [], [Item("loose", 20), Item("card", 7)], [Link("second", "2"), Link("first", "1")]);

        var found = MainViewModel.AnimationsOf(contents).OrderBy(static entry => entry.Order).Select(static entry => entry.Animation.Name);

        Assert.Equal(["first", "second", "loose"], found);
    }
}
