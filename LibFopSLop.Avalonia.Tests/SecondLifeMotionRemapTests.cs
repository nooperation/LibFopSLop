using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeMotionRemapTests
{
    [Fact]
    public void WalkRunAndSitFollowTheShapesSex()
    {
        // LLVOAvatar::remapMotionID with UseNewWalkRun on.
        Assert.Equal(SecondLifeMotionRemap.FemaleWalkNew, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.Walk, female: true));
        Assert.Equal(SecondLifeMotionRemap.FemaleRunNew, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.Run, female: true));
        Assert.Equal(SecondLifeMotionRemap.SitFemale, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.Sit, female: true));
        Assert.Equal(SecondLifeMotionRemap.WalkNew, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.Walk, female: false));
        Assert.Equal(SecondLifeMotionRemap.RunNew, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.Run, female: false));
        Assert.Equal(SecondLifeMotionRemap.Sit, SecondLifeMotionRemap.Remap(SecondLifeMotionRemap.SitFemale, female: false));
        var other = Guid.NewGuid();
        Assert.Equal(other, SecondLifeMotionRemap.Remap(other, female: true));
    }

    [Fact]
    public void SexComesFromTheMaleParameter()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var index = -1;
        for (var i = 0; i < definition.TransmittedParameters.Count; i++)
        {
            if (definition.TransmittedParameters[i].Id == SecondLifeMotionRemap.MaleParameterId)
            {
                index = i;
            }
        }

        Assert.True(index >= 0);
        var parameters = new byte[definition.TransmittedParameters.Count];
        Assert.True(SecondLifeMotionRemap.IsFemale(definition, parameters, null));
        parameters[index] = 255;
        Assert.False(SecondLifeMotionRemap.IsFemale(definition, parameters, null));
        // A worn shape overrides the transmitted byte; nothing known is female (default weight 0).
        Assert.True(SecondLifeMotionRemap.IsFemale(definition, parameters, new Dictionary<int, float> { [80] = 0f }));
        Assert.True(SecondLifeMotionRemap.IsFemale(definition, [], null));
    }
}
