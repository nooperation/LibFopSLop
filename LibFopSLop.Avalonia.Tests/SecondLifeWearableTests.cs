using System.Text;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeWearableTests
{
    [Fact]
    public void WearableDecodesTypeParametersAndTextureMap()
    {
        var textureId = Guid.Parse("26c0d445-7377-4b37-93be-956198377466");
        var asset = Encoding.UTF8.GetBytes(
            "LLWearable version 22\n" +
            "Test Shirt\n" +
            "A test wearable\n" +
            "\n" +
            " permissions 0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            " sale_info 0\n" +
            "    0\n" +
            "    0\n" +
            "    0\n" +
            "    \n" +
            "type 4\n" +
            "parameters 2\n" +
            "11000 0.5\n" +
            "11001 1\n" +
            "textures 1\n" +
            "1 " + textureId.ToString("D") + "\n");

        var wearable = SecondLifeWearable.Parse(asset);

        Assert.Equal("Test Shirt", wearable.Name);
        Assert.Equal("A test wearable", wearable.Description);
        Assert.Equal(4, wearable.Type);
        Assert.Equal(0.5f, wearable.Parameters[11000]);
        Assert.Equal(1f, wearable.Parameters[11001]);
        Assert.Equal(textureId, wearable.Textures[SecondLifeAvatarTextureIndices.UpperShirt]);
    }

    [Fact]
    public void WearableRejectsOutOfRangeTextureIndex()
    {
        var asset = Encoding.UTF8.GetBytes(
            "LLWearable version 22\nname\ndescription\ntype 4\nparameters 0\ntextures 1\n43 26c0d445-7377-4b37-93be-956198377466\n");

        Assert.Throws<InvalidDataException>(() => SecondLifeWearable.Parse(asset));
    }
}
