using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class OwnClothingReleaseTests
{
    [Fact]
    public async Task TheOutfitLooksTheSameAfterItsTexturesWereLetGoOf()
    {
        var paint = Guid.NewGuid();
        var loads = 0;
        var isReachable = true;
        var service = new SecondLifeSelfWearableService((_, id, _) =>
        {
            if (isReachable == false)
            {
                throw new IOException("no network");
            }

            loads++;
            return Task.FromResult<WorldTextureAsset?>(new WorldTextureAsset(id, 2, 2, [200, 10, 10, 255, 10, 200, 10, 255, 10, 10, 200, 255, 90, 90, 90, 255], HasAlpha: false));
        });
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var skin = new SecondLifeWornWearable(
            Guid.NewGuid(),
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Skin", string.Empty, 13, 18, 1),
            SecondLifeWearableTypes.Skin,
            new SecondLifeWearable("Skin", string.Empty, 1, new Dictionary<int, float>(), new Dictionary<int, Guid> { [0] = paint }));
        service.SeedForTests([skin], definition.ParametersById.Values.ToDictionary(parameter => parameter.Id, parameter => parameter.DefaultWeight), SecondLifeVisualParamSex.Female);
        var cache = (ITrimmableCache)service;

        // Not used for long, but used now
        service.ReleaseIfIdle(TimeSpan.FromMinutes(1));
        Assert.True(service.HasWornTextures);

        service.ReleaseIfIdle(TimeSpan.Zero);
        Assert.False(service.HasWornTextures);
        await service.EnsureWornTexturesAsync(null!, CancellationToken.None);
        Assert.Equal((1, 16L), (loads, cache.EstimatedBytes));
        var before = Head();

        // The editor needs them at every step of a slider
        service.IsEditing = true;
        service.ReleaseIfIdle(TimeSpan.Zero);
        Assert.True(service.HasWornTextures);
        service.IsEditing = false;

        // Under pressure too, but not between loading and composing
        Assert.Equal(0, cache.Trim(MemoryPressure.Critical));
        service.ReleaseIfIdle(TimeSpan.Zero);
        Assert.Equal((0L, 1L), (cache.EstimatedBytes, service.Released.Releases));

        isReachable = false;
        await Assert.ThrowsAsync<IOException>(() => service.EnsureWornTexturesAsync(null!, CancellationToken.None));
        Assert.False(service.HasWornTextures);
        isReachable = true;
        await service.EnsureWornTexturesAsync(null!, CancellationToken.None);
        await service.EnsureWornTexturesAsync(null!, CancellationToken.None);
        Assert.Equal(2, loads);
        Assert.Equal(before, Head());

        byte[] Head() => service.Recompose(new Dictionary<Guid, SecondLifeWearable>())!.Textures.Single(static region => region.BodyRegion == "head").Rgba;
    }
}
