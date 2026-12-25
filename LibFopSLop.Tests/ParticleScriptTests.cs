using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Tests;

public sealed class ParticleScriptTests
{
    private static readonly SimParticleSystem s_system = new()
    {
        SourceFlags = SimParticleSourceFlags.UseNewAngle,
        Pattern = SimParticlePatterns.AngleCone,
        BurstRate = 0.1f,
        BurstPartCount = 6,
        BurstSpeedMaximum = 2,
        OuterAngle = 0.5f,
        Acceleration = new Vector3(0, 0, -1.25f),
        Particle = new SimParticleData
        {
            Flags = SimParticleFlags.InterpolateColor | SimParticleFlags.Emissive | SimParticleFlags.BlendBlock,
            MaxAge = 3,
            StartColor = new Vector4(1, 0.5f, 0, 1),
            BlendSource = 7,
            BlendDest = 9,
        },
    };

    [Fact]
    public void ScriptHasTheRulesOfTheSystem()
    {
        var script = ParticleScript.Write(s_system, ParticleTarget.None);

        Assert.StartsWith(ParticleScript.Header, script);
        Assert.Contains("PSYS_PART_FLAGS, PSYS_PART_INTERP_COLOR_MASK | PSYS_PART_EMISSIVE_MASK,", script);
        Assert.Contains("PSYS_SRC_PATTERN, PSYS_SRC_PATTERN_ANGLE_CONE,", script);
        Assert.Contains("PSYS_PART_START_COLOR, <1.0, 0.5, 0.0>,", script);
        Assert.Contains("PSYS_SRC_BURST_PART_COUNT, 6,", script);
        Assert.Contains("PSYS_SRC_ACCEL, <0.0, 0.0, -1.25>,", script);
        Assert.Contains("PSYS_SRC_ANGLE_END, 0.5,", script);
        Assert.Contains("PSYS_SRC_MAX_AGE, 0.0\n        ]);", script);
        Assert.DoesNotContain("TEXTURE", script);
        Assert.DoesNotContain("GLOW", script);
        Assert.DoesNotContain("BLEND", script);
        Assert.DoesNotContain("TARGET", script);
        Assert.Equal(script.Count(static letter => letter == '{'), script.Count(static letter => letter == '}'));
    }

    [Fact]
    public void ScriptHasTextureGlowAndMixingWhenTheyAreSet()
    {
        var texture = Guid.NewGuid();
        var script = ParticleScript.Write(
            s_system with { TextureId = texture, Particle = s_system.Particle with { StartGlow = 0.2f, BlendDest = 0 } },
            ParticleTarget.None);

        Assert.Contains($"PSYS_SRC_TEXTURE, \"{texture:D}\"", script);
        Assert.Contains("PSYS_PART_START_GLOW, 0.2,", script);
        Assert.Contains("PSYS_PART_BLEND_FUNC_SOURCE, PSYS_PART_BF_SOURCE_ALPHA,", script);
        Assert.Contains("PSYS_PART_BLEND_FUNC_DEST, PSYS_PART_BF_ONE", script);
    }

    [Theory]
    [InlineData(ParticleTarget.Self, "PSYS_SRC_TARGET_KEY, llGetKey()", false)]
    [InlineData(ParticleTarget.Owner, "PSYS_SRC_TARGET_KEY, llGetOwner()", true)]
    [InlineData(ParticleTarget.Id, "PSYS_SRC_TARGET_KEY, (key)\"0c000000-0000-0000-0000-000000000000\"", false)]
    public void OnlyAScriptThatAsksForTheOwnerFollowsANewOne(ParticleTarget target, string rule, bool resets)
    {
        var script = ParticleScript.Write(s_system with { TargetId = Guid.Parse("0c000000-0000-0000-0000-000000000000") }, target);

        Assert.Contains(rule, script);
        Assert.Equal(resets, script.Contains("CHANGED_OWNER"));
    }

    [Fact]
    public void RoundedNumbersAreTheSameSystem()
    {
        var seen = s_system with { BurstRate = 0.09765625f, OuterAngle = 0.5f - (1f / 40), Particle = s_system.Particle with { Flags = s_system.Particle.Flags | SimParticleFlags.GlowBlock } };

        Assert.True(ParticleScript.IsSame(s_system, seen));
        Assert.False(ParticleScript.IsSame(s_system, seen with { BurstPartCount = 7 }));
        Assert.False(ParticleScript.IsSame(s_system, seen with { Acceleration = Vector3.Zero }));
        Assert.False(ParticleScript.IsSame(s_system, seen with { Particle = seen.Particle with { Flags = 0 } }));
    }
}
