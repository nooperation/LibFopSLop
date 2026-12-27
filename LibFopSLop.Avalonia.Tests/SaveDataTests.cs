using System.Collections.Concurrent;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SaveDataTests
{
    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u, false)]
    [InlineData(2u, true)]
    [InlineData(4u, true)]
    [InlineData(0x20001u, false)]
    [InlineData(0x40001u, true)]
    [InlineData(0x10001u, true)]
    public void AConnectionThatCostsIsMetered(uint cost, bool isMetered) => Assert.Equal(isMetered, ConnectionCost.IsMeteredCost(cost));

    [Fact]
    public void AskingTheSystemNeverFails() => _ = ConnectionCost.IsMetered();

    [Fact]
    public async Task SavingLoadsOneStepCoarserAndNeverWhole()
    {
        var service = new WorldTextureAssetService { SavesData = true };
        var world = new Loads();
        var hud = new Loads();
        service.SetFullDetail(new HashSet<Guid> { hud.Id });
        await service.GetForTestAsync(world.Id, bake: false, world.PartAsync, world.WholeAsync);
        await service.GetForTestAsync(hud.Id, bake: false, hud.PartAsync, hud.WholeAsync);
        Assert.Equal(["part 512"], world.Asked);
        Assert.Equal(["part 1024"], hud.Asked);

        // A near one is refined with the whole asset, but not while saving; a HUD is
        var demand = new Dictionary<Guid, int> { [world.Id] = 0, [hud.Id] = 0 };
        await hud.WaitForAsync(2, () => service.UpdateDemand(demand));
        Assert.Equal(["part 1024", "whole 1024"], hud.Asked);
        Assert.Equal(["part 512"], world.Asked);

        service.SavesData = false;
        await world.WaitForAsync(2, () => service.UpdateDemand(demand));
        Assert.Equal(["part 512", "whole 1024"], world.Asked);
    }

    [Fact]
    public async Task AFartherOneThatComesCloseGetsALongerPart()
    {
        var service = new WorldTextureAssetService { SavesData = true };
        var loads = new Loads();
        await service.GetForTestAsync(loads.Id, bake: false, loads.PartAsync, loads.WholeAsync, demandPriority: 3);
        Assert.Equal(["part 128"], loads.Asked);
        await loads.WaitForAsync(2, () => service.UpdateDemand(new Dictionary<Guid, int> { [loads.Id] = 0 }));
        Assert.Equal(["part 128", "part 512"], loads.Asked);
    }

    private sealed class Loads
    {
        private readonly ConcurrentQueue<string> _asked = new();

        public Guid Id { get; } = Guid.NewGuid();

        public string[] Asked => [.. _asked];

        public Task<WorldTextureAsset?> PartAsync(int dimension) => Answer("part", dimension, preview: true);

        public Task<WorldTextureAsset?> WholeAsync(int dimension) => Answer("whole", dimension, preview: false);

        private Task<WorldTextureAsset?> Answer(string kind, int dimension, bool preview)
        {
            _asked.Enqueue($"{kind} {dimension}");
            return Task.FromResult<WorldTextureAsset?>(new WorldTextureAsset(Id, dimension, dimension, [], HasAlpha: false) { Preview = preview });
        }

        /// <summary>Scans again and again, as the viewer does: what a load left is noted a moment after it.</summary>
        public async Task WaitForAsync(int count, Action scan)
        {
            for (var turn = 0; turn < 200 && _asked.Count < count; turn++)
            {
                scan();
                await Task.Delay(10);
            }
        }
    }
}
