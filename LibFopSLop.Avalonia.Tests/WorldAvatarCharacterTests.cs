using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldAvatarCharacterTests
    {
        private static readonly Lazy<SecondLifeSkeleton> s_skeleton = new(SecondLifeSkeleton.LoadDefault);
        private static readonly Lazy<SecondLifeAvatarDefinition> s_definition = new(SecondLifeAvatarDefinition.LoadDefault);

        [Fact]
        public void SkeletonMatchesTheViewerJointHierarchy()
        {
            var skeleton = s_skeleton.Value;

            Assert.Equal(159, skeleton.Bones.Count);
            Assert.True(skeleton.TryGetBone("mPelvis", out var pelvis));
            Assert.True(pelvis.IsBaseSupport);
            Assert.Contains("hip", pelvis.Aliases);
            Assert.True(skeleton.TryGetBone("mHead", out var head));
            Assert.True(head.ParentIndex >= 0);
            Assert.Equal("mNeck", skeleton.Bones[head.ParentIndex].Name);
            Assert.True(skeleton.IndexOf("avatar_mHead") == head.Index);
        }

        [Fact]
        public void AvatarDefinitionParsesLayerSetsAndGlobalColors()
        {
            var definition = s_definition.Value;

            Assert.Equal(11, definition.LayerSets.Count);
            Assert.True(definition.LayerSets.TryGetValue("upper_body", out var upper));
            Assert.True(upper.Width >= 512);
            Assert.Contains(upper.Layers, layer => layer.LocalTextureName == "upper_shirt");
            Assert.Contains(upper.Layers, layer => layer.LocalTextureName == "upper_alpha" && layer.IsVisibilityMask);
            Assert.Contains(upper.Layers, layer => layer.ColorParams.Count > 0);
            Assert.Equal(3, definition.GlobalColors.Count);
            Assert.Contains("skin_color", definition.GlobalColors.Keys);
            Assert.NotEmpty(definition.GlobalColors["skin_color"].ColorParams);
        }

        [Fact]
        public void AvatarDefinitionUsesTheViewerTransmissionOrder()
        {
            var definition = s_definition.Value;

            Assert.Equal(253, definition.TransmittedParameters.Count);
            Assert.Equal(1, definition.TransmittedParameters[0].Id);
            Assert.Equal(25, IndexOfId(definition, 33));
            Assert.Equal(SecondLifeVisualParamSex.Both, definition.GetParameter(33)!.Sex);
            Assert.True(definition.GetParameter("male") is { IsDriver: true });
            Assert.Contains(definition.GetParameter(1)!.DrivenParameters, driven => driven.DrivenId == 20001);
        }

        [Fact]
        public void BaseMeshesMatchTheViewerVertexAndJointData()
        {
            var head = SecondLifeAvatarGeometryBuilder.LoadMesh("avatar_head.llm");

            Assert.Equal(1132, head.VertexCount);
            Assert.Equal(1844, head.TriangleCount);
            Assert.Equal(2, head.JointNames.Count);
            Assert.Equal("mHead", head.JointNames[0]);
            Assert.Equal("mNeck", head.JointNames[1]);
            Assert.Equal(95, head.Morphs.Count);
            Assert.True(head.Morphs.ContainsKey("Big_Brow"));

            var lower = SecondLifeAvatarGeometryBuilder.LoadMesh("avatar_lower_body.llm");
            Assert.Equal(977, lower.VertexCount);
            Assert.Equal(1654, lower.TriangleCount);
        }

        [Fact]
        public void DefaultGeometryUsesViewerMeshBoundsAndBakedFaces()
        {
            var geometry = SecondLifeAvatarGeometryBuilder.BuildDefault(
                ReadOnlySpan<byte>.Empty,
                new SecondLifeAvatarGeometryOptions
                {
                    IncludeHair = false,
                    IncludeSkirt = false,
                    IncludeEyes = false,
                });

            Assert.True(geometry.VertexCount > 4000);
            Assert.True(geometry.TriangleCount > 7000);
            Assert.Contains(SecondLifeAvatarGeometryBuilder.HeadMaterialFace, geometry.MaterialSlots);
            Assert.Contains(SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace, geometry.MaterialSlots);
            Assert.Contains(SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace, geometry.MaterialSlots);

            var bounds = Bounds(geometry);
            Assert.InRange(bounds.Min.Z, -1.12f, -1.02f);
            Assert.InRange(bounds.Max.Z, 0.73f, 0.93f);
            Assert.InRange(bounds.Min.Y, -0.9f, -0.5f);
            Assert.InRange(bounds.Max.Y, 0.5f, 0.9f);
        }

        [Fact]
        public void HeightParameterChangesTheSkinnedBody()
        {
            var definition = s_definition.Value;
            var defaultBytes = CreateDefaultWeightBytes(definition);
            var options = new SecondLifeAvatarGeometryOptions
            {
                IncludeHair = false,
                IncludeSkirt = false,
                IncludeEyes = false,
            };

            var baseline = SecondLifeAvatarGeometryBuilder.Build(definition, defaultBytes, options);
            var tallBytes = (byte[])defaultBytes.Clone();
            tallBytes[IndexOfId(definition, 33)] = byte.MaxValue;
            var tall = SecondLifeAvatarGeometryBuilder.Build(definition, tallBytes, options);

            var baselineHeight = Bounds(baseline).Max.Z;
            var tallHeight = Bounds(tall).Max.Z;
            Assert.True(tallHeight > baselineHeight + 0.03f);
        }

        [Fact]
        public void DriverParametersApplyTheirMorphAndSkeletonTargets()
        {
            var definition = s_definition.Value;
            var defaultBytes = CreateDefaultWeightBytes(definition);
            var options = new SecondLifeAvatarGeometryOptions
            {
                IncludeHair = false,
                IncludeSkirt = false,
                IncludeEyes = false,
            };

            var baseline = SecondLifeAvatarGeometryBuilder.Build(definition, defaultBytes, options);
            var browBytes = (byte[])defaultBytes.Clone();
            browBytes[IndexOfId(definition, 1)] = byte.MaxValue;
            var brow = SecondLifeAvatarGeometryBuilder.Build(definition, browBytes, options);

            Assert.Equal(baseline.VertexCount, brow.VertexCount);
            var changed = 0;
            for (var index = 0; index < baseline.VertexCount; index++)
            {
                if (Vector3.DistanceSquared(baseline.Positions[index], brow.Positions[index]) > 0.000001f)
                {
                    changed++;
                }
            }

            Assert.True(changed > 50);
        }

        [Fact]
        public void EyeMeshesArePlacedOnTheEyeJoints()
        {
            var geometry = SecondLifeAvatarGeometryBuilder.BuildDefault(
                ReadOnlySpan<byte>.Empty,
                new SecondLifeAvatarGeometryOptions
                {
                    IncludeHair = false,
                    IncludeSkirt = false,
                    IncludeEyes = true,
                });

            var eyePositions = new List<Vector3>();
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                if (geometry.MaterialSlots[index] == SecondLifeAvatarGeometryBuilder.EyesMaterialFace)
                {
                    eyePositions.Add(geometry.Positions[index]);
                }
            }

            Assert.True(eyePositions.Count > 200);
            Assert.InRange(eyePositions.Min(position => position.Z), 0.58f, 0.78f);
            Assert.InRange(eyePositions.Max(position => position.Z), 0.63f, 0.83f);
        }

        [Fact]
        public void HiddenBodyPartsProduceEmptyGeometryInsteadOfAProxy()
        {
            var geometry = SecondLifeAvatarGeometryBuilder.BuildDefault(
                ReadOnlySpan<byte>.Empty,
                new SecondLifeAvatarGeometryOptions
                {
                    IncludeHead = false,
                    IncludeUpperBody = false,
                    IncludeLowerBody = false,
                    IncludeHair = false,
                    IncludeSkirt = false,
                    IncludeEyes = false,
                    IncludeEyelashes = false,
                });

            Assert.Equal(0, geometry.VertexCount);
            Assert.Equal(0, geometry.TriangleCount);
            Assert.False(SecondLifeAvatarTextureIds.IsRenderable(SecondLifeAvatarTextureIds.Invisible));
            Assert.False(SecondLifeAvatarTextureIds.IsRenderable(SecondLifeAvatarTextureIds.DefaultAvatar));
            Assert.True(SecondLifeAvatarTextureIds.IsRenderable(new Guid("88888888-8888-8888-8888-888888888888")));
        }

        [Fact]
        public void AttachmentPointsMatchTheViewerJoints()
        {
            var definition = s_definition.Value;

            Assert.Equal(55, definition.AttachmentPoints.Count);
            var skull = definition.GetAttachmentPoint(2);
            Assert.NotNull(skull);
            Assert.Equal("Skull", skull.Name);
            Assert.Equal("mHead", skull.Joint);
            Assert.Equal("ATTACH_HEAD", skull.Location);
            Assert.False(skull.IsHud);

            var rightHand = definition.GetAttachmentPoint(6);
            Assert.NotNull(rightHand);
            Assert.Equal("mWristRight", rightHand.Joint);

            var hud = definition.GetAttachmentPoint(31);
            Assert.NotNull(hud);
            Assert.True(hud.IsHud);
            Assert.Equal("mScreen", hud.Joint);
        }

        [Fact]
        public void AttachmentTransformFollowsThePosedBone()
        {
            var definition = s_definition.Value;
            var skeleton = s_skeleton.Value;
            var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, null);
            var attachmentPoint = definition.GetAttachmentPoint(2)!;
            var attachment = new WorldSceneObject(
                new Guid("12121212-3434-5656-7878-909090909090"),
                1,
                100,
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = 2,
            };

            var world = WorldAttachmentTransforms.Compose(attachment, attachmentPoint, pose, Matrix4x4.Identity);
            var headIndex = skeleton.IndexOf("mHead");
            // LLXformMatrix::update scales the attachment point's offset by the parent joint's scale.
            Assert.NotEqual(Vector3.One, pose.LocalScales[headIndex]);
            var expected = pose.WorldPositions[headIndex]
                + Vector3.Transform(attachmentPoint.Position * pose.LocalScales[headIndex], pose.WorldRotations[headIndex]);
            var actual = Vector3.Transform(Vector3.Zero, world);

            Assert.Equal(expected.X, actual.X, 3);
            Assert.Equal(expected.Y, actual.Y, 3);
            Assert.Equal(expected.Z, actual.Z, 3);
        }

        [Fact]
        public void InvalidBinaryMeshIsRejected()
        {
            var data = new byte[64];

            Assert.Throws<InvalidDataException>(() => SecondLifePolyMesh.Load("broken.llm", data));
        }

        private static int IndexOfId(SecondLifeAvatarDefinition definition, int id)
        {
            for (var index = 0; index < definition.TransmittedParameters.Count; index++)
            {
                if (definition.TransmittedParameters[index].Id == id)
                {
                    return index;
                }
            }

            throw new InvalidOperationException($"Visual parameter {id} is not transmitted.");
        }

        private static byte[] CreateDefaultWeightBytes(SecondLifeAvatarDefinition definition)
        {
            var bytes = new byte[definition.TransmittedParameters.Count];
            for (var index = 0; index < bytes.Length; index++)
            {
                var parameter = definition.TransmittedParameters[index];
                var range = parameter.MaxWeight - parameter.MinWeight;
                var normalized = range > 0
                    ? (parameter.DefaultWeight - parameter.MinWeight) / range
                    : 0;
                bytes[index] = (byte)Math.Clamp(MathF.Round(normalized * byte.MaxValue), 0, byte.MaxValue);
            }

            return bytes;
        }

        private static (Vector3 Min, Vector3 Max) Bounds(WorldAvatarGeometry geometry)
        {
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var position in geometry.Positions)
            {
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
            }

            return (min, max);
        }
    }
}
