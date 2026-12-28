using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class BetweenFramesTests
{
    [Fact]
    public void WhatTheAvatarWearsStaysWithIt()
    {
        var before = new WorldRigidPose(new Vector3(120f, 90f, 23f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f));
        var now = new WorldRigidPose(new Vector3(120.2f, 90.1f, 23.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f));
        var eye = new Vector3(117f, 90f, 24f);
        var hat = new Vector3(0.1f, 0.2f, 0.9f);

        var movement = WorldViewport.BodyMovement(before, now, eye);

        var old = SecondLifeCoordinates.ToRenderPosition(before.Position + Vector3.Transform(hat, before.Rotation) - eye);
        var expected = SecondLifeCoordinates.ToRenderPosition(now.Position + Vector3.Transform(hat, now.Rotation) - eye);
        Assert.True(Vector3.Distance(expected, Vector3.Transform(old, movement)) < 1e-4f);
    }

    [Fact]
    public void AStandingAvatarDoesNotMoveAnything()
    {
        var pose = new WorldRigidPose(new Vector3(10f, 20f, 30f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.2f));
        var point = new Vector3(3f, -2f, 5f);

        Assert.True(Vector3.Distance(point, Vector3.Transform(point, WorldViewport.BodyMovement(pose, pose, new Vector3(9f, 9f, 9f)))) < 1e-4f);
    }

    [Theory]
    [InlineData(GlProfileType.OpenGLES)]
    [InlineData(GlProfileType.OpenGL)]
    public void TheShaderEncodesItsColourAsTheUsualLastPassDoes(GlProfileType profile)
    {
        var sources = WorldViewport.GetBetweenShaderSources(profile);

        Assert.NotEmpty(sources);
        Assert.All(sources, static source =>
        {
            Assert.Contains("displayEncode(colour)", source.FragmentShader, StringComparison.Ordinal);
            Assert.Contains("uLegacyGamma", source.FragmentShader, StringComparison.Ordinal);
        });
    }
}
