using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifePhysicsTests
{
    [Fact]
    public void MeshLoaderSynthesizesTheViewerPhysicsMorphClones()
    {
        var skirt = SecondLifeAvatarGeometryBuilder.LoadMesh("avatar_skirt.llm");
        Assert.True(skirt.Morphs.TryGetValue("skirt_belly", out var skirtSource));
        Assert.True(skirt.Morphs.TryGetValue("Belly_Physics_Skirt_UpDown_Driven", out var skirtDriven));
        Assert.Same(skirtSource!.VertexIndexes, skirtDriven!.VertexIndexes);
        for (var index = 0; index < skirtDriven.PositionDeltas.Length; index++)
        {
            Assert.Equal(new Vector3(0, 0, 0.05f), skirtDriven.PositionDeltas[index]);
            Assert.Equal(Vector3.Zero, skirtDriven.NormalDeltas[index]);
        }

        var upper = SecondLifeAvatarGeometryBuilder.LoadMesh("avatar_upper_body.llm");
        Assert.True(upper.Morphs.ContainsKey("Breast_Physics_UpDown_Driven"));
        Assert.True(upper.Morphs.ContainsKey("Breast_Physics_InOut_Driven"));
        Assert.True(upper.Morphs.ContainsKey("Breast_Physics_LeftRight_Driven"));
        Assert.True(upper.Morphs.ContainsKey("Belly_Physics_Torso_UpDown_Driven"));
    }

    [Fact]
    public void PhysicsDrivenWeightMovesTheSkirtGeometry()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var driven = definition.GetParameter("Belly_Physics_Skirt_UpDown_Driven");
        Assert.NotNull(driven);
        var options = new SecondLifeAvatarGeometryOptions { IncludeSkirt = true };
        var rest = SecondLifeAvatarGeometryBuilder.BuildDefault(
            ReadOnlySpan<byte>.Empty,
            options,
            animationSample: null);
        var posed = SecondLifeAvatarGeometryBuilder.BuildDefault(
            ReadOnlySpan<byte>.Empty,
            options,
            animationSample: null,
            new Dictionary<int, float> { [driven!.Id] = driven.MaxWeight });

        Assert.Equal(rest.Positions.Length, posed.Positions.Length);
        Assert.True(rest.Positions.Length > 0);
        var maximumDelta = 0f;
        for (var index = 0; index < rest.Positions.Length; index++)
        {
            maximumDelta = MathF.Max(maximumDelta, Vector3.Distance(rest.Positions[index], posed.Positions[index]));
        }

        Assert.True(maximumDelta > 0.01f, $"The driven physics morph did not move the skirt (max {maximumDelta}).");
    }

    [Fact]
    public void PhysicsMotionStepsDrivenWeightsForAnAcceleratingJoint()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var motion = SecondLifePhysicsMotion.Create(definition, SecondLifePhysicsMotionKind.BreastUpDown);
        Assert.NotNull(motion);
        var weights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(ReadOnlySpan<byte>.Empty);
        var maxEffect = definition.GetParameter("Breast_Physics_UpDown_Max_Effect");
        Assert.NotNull(maxEffect);
        // Max Effect 3 pushes the normalized position past the driven parameter's range; the viewer
        // clamps setVisualParamWeight, so the reported weights must stay inside each parameter range.
        weights[maxEffect!.Id] = maxEffect.MaxWeight;

        var drivenWeights = new Dictionary<int, float>();
        var droveVisuals = false;
        for (var frame = 0; frame < 120; frame++)
        {
            var time = frame / 20.0;
            var height = 0.5 * 20.0 * time * time;
            droveVisuals |= motion!.Update(
                time,
                new Vector3(0, 0, (float)height),
                Matrix4x4.Identity,
                weights,
                drivenWeights);
        }

        Assert.True(drivenWeights.Count > 0);
        Assert.True(droveVisuals);
        foreach (var pair in drivenWeights)
        {
            var parameter = definition.GetParameter(pair.Key);
            Assert.NotNull(parameter);
            Assert.True(float.IsFinite(pair.Value));
            Assert.InRange(pair.Value, parameter!.MinWeight, parameter.MaxWeight);
        }
    }

    [Fact]
    public void PhysicsMotionAtRestWithZeroMaxEffectKeepsDrivenWeightsAtRest()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var motion = SecondLifePhysicsMotion.Create(definition, SecondLifePhysicsMotionKind.ButtUpDown);
        Assert.NotNull(motion);
        var weights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(ReadOnlySpan<byte>.Empty);
        var drivenWeights = new Dictionary<int, float>();
        for (var frame = 0; frame < 20; frame++)
        {
            motion!.Update(
                frame / 20.0,
                new Vector3(0, 0, 0.1f),
                Matrix4x4.Identity,
                weights,
                drivenWeights);
        }

        Assert.All(drivenWeights.Values, value => Assert.Equal(0f, value, 4));
    }

    [Fact]
    public void PhysicsMotionSurvivesNonFiniteJointSamples()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var motion = SecondLifePhysicsMotion.Create(definition, SecondLifePhysicsMotionKind.BellyUpDown);
        Assert.NotNull(motion);
        var weights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(ReadOnlySpan<byte>.Empty);
        var drivenWeights = new Dictionary<int, float>();
        motion!.Update(0, Vector3.Zero, Matrix4x4.Identity, weights, drivenWeights);
        motion.Update(0.05, new Vector3(0, 0, 0.2f), Matrix4x4.Identity, weights, drivenWeights);
        var updated = motion.Update(
            0.1,
            new Vector3(float.NaN, 0, 0),
            Matrix4x4.Identity,
            weights,
            drivenWeights);

        Assert.False(updated);
        Assert.All(drivenWeights.Values, value => Assert.True(float.IsFinite(value)));
    }

    [Fact]
    public void PhysicsControllerRegistersAllSixViewerMotions()
    {
        var controller = SecondLifeAvatarPhysicsController.Create(SecondLifeAvatarGeometryBuilder.Definition);

        Assert.NotNull(controller);
        Assert.Equal(6, controller!.Motions.Count);
        Assert.Contains(controller.Motions, motion => motion.Kind == SecondLifePhysicsMotionKind.BreastUpDown && motion.JointName == "mChest");
        Assert.Contains(controller.Motions, motion => motion.Kind == SecondLifePhysicsMotionKind.BellyUpDown && motion.JointName == "mPelvis");
        Assert.Contains(controller.Motions, motion => motion.Kind == SecondLifePhysicsMotionKind.BellyUpDown && motion.HasDrivenParameters);
    }
}
