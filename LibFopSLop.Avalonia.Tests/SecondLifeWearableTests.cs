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

    [Theory]
    [InlineData(0.59f, ".59")]
    [InlineData(-0.59f, "-.59")]
    [InlineData(1.2f, "1.2")]
    [InlineData(24f, "24")]
    [InlineData(0f, "0")]
    [InlineData(-2.3f, "-2.3")]
    [InlineData(0.75f, ".75")]
    [InlineData(10.5f, "10.5")]
    public void TerseWeightMatchesTheViewerFormatter(float weight, string expected)
    {
        Assert.Equal(expected, SecondLifeWearable.TerseWeight(weight));
    }

    [Fact]
    public void WriteEmitsEveryParamAndTextureSlotOfTheTypeAndKeepsPermissions()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var textureId = Guid.Parse("26c0d445-7377-4b37-93be-956198377466");
        var source = Encoding.UTF8.GetBytes(
            "LLWearable version 22\n" +
            "My Skin\n" +
            "desc\n" +
            "\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n\t\towner_mask\t7fffffff\n\t}\n" +
            "\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n" +
            "type 1\n" +
            "parameters 1\n" +
            "111 0.25\n" +
            "textures 1\n" +
            "5 " + textureId.ToString("D") + "\n");
        var wearable = SecondLifeWearable.Parse(source);
        var edited = wearable with { Parameters = new Dictionary<int, float>(wearable.Parameters) { [110] = 0.4f } };

        var text = Encoding.UTF8.GetString(edited.Write(definition));
        var reparsed = SecondLifeWearable.Parse(Encoding.UTF8.GetBytes(text));

        Assert.StartsWith("LLWearable version 22\nMy Skin\ndesc\n\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n", text, StringComparison.Ordinal);
        Assert.Contains("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\ntype 1\n", text, StringComparison.Ordinal);
        var skinIds = definition.ParametersById.Values
            .Where(parameter => parameter.Editor?.Wearable == "skin")
            .Select(parameter => parameter.Id)
            .Order()
            .ToArray();
        Assert.Equal(skinIds, reparsed.Parameters.Keys.Order().ToArray());
        Assert.Contains($"parameters {skinIds.Length}\n", text, StringComparison.Ordinal);
        // Param lines are in ascending id order, as the viewer's std::map export writes them.
        var lines = text.Split('\n');
        var first = Array.IndexOf(lines, $"parameters {skinIds.Length}") + 1;
        Assert.Equal(skinIds, lines.Skip(first).Take(skinIds.Length).Select(line => int.Parse(line.Split(' ')[0])).ToArray());
        Assert.Equal(0.25f, reparsed.Parameters[111]);
        Assert.Equal(0.4f, reparsed.Parameters[110]);
        var untouched = skinIds.First(id => id is not (110 or 111));
        Assert.Equal(
            float.Parse(SecondLifeWearable.TerseWeight(definition.ParametersById[untouched].DefaultWeight), System.Globalization.CultureInfo.InvariantCulture),
            reparsed.Parameters[untouched]);
        // Skin owns head/upper/lower body paint; missing slots take IMG_DEFAULT_AVATAR.
        Assert.Equal([0, 5, 6], reparsed.Textures.Keys.Order().ToArray());
        Assert.Equal(textureId, reparsed.Textures[5]);
        Assert.Equal(SecondLifeWearableTypes.DefaultAvatarTexture, reparsed.Textures[0]);
        Assert.Equal(wearable.LegacyBlocks, reparsed.LegacyBlocks);
    }

    [Fact]
    public void WriteGivesClothingSlotsTheirNamedDefaults()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var shirt = new SecondLifeWearable("Shirt", string.Empty, 4, new Dictionary<int, float>(), new Dictionary<int, Guid>());

        var reparsed = SecondLifeWearable.Parse(shirt.Write(definition));

        Assert.Equal(Guid.Parse("5748decc-f629-461c-9a36-a35a221fe21f"), reparsed.Textures[SecondLifeAvatarTextureIndices.UpperShirt]);
        Assert.Single(reparsed.Textures);
        Assert.Contains("sale_type\tnot", reparsed.LegacyBlocks, StringComparison.Ordinal);
        Assert.Equal(definition.ParametersById[803].DefaultWeight, reparsed.Parameters[803]);
    }

    [Fact]
    public void WearableTypeTablesFollowTheViewerDictionaries()
    {
        Assert.Equal("gloves", SecondLifeWearableTypes.Name(9));
        Assert.Equal("skirt", SecondLifeWearableTypes.Name(12));
        Assert.True(SecondLifeWearableTypes.IsBodyPart(SecondLifeWearableTypes.Eyes));
        Assert.False(SecondLifeWearableTypes.IsBodyPart(4));
        Assert.Equal([21, 22, 23, 24, 25], SecondLifeWearableTypes.TextureSlots(SecondLifeWearableTypes.Alpha).ToArray());
        Assert.Equal(11, SecondLifeWearableTypes.TextureSlots(SecondLifeWearableTypes.Universal).Length);
        Assert.Equal(-1, SecondLifeWearableTypes.TextureOwner(8));
        Assert.Equal(Guid.Parse("6522e74d-1660-4e7f-b601-6f48c1659a77"), SecondLifeWearableTypes.DefaultTexture(3));
    }
}
