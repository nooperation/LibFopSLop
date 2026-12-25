using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Tests
{
    public sealed class ObjectBlueprintTests
    {
        private static ObjectBlueprint Example()
        {
            var face = new ObjectSurfaceFace(BlueprintsClient.BlankTexture, 10, 20, 30, 255, 1.5f, 2, -100, 200, 300, 0x60, 2, 9, Guid.Empty);
            return new ObjectBlueprint
            {
                Objects =
                [
                    new BlueprintObject
                    {
                        Phantom = true,
                        Parts =
                        [
                            new BlueprintPart
                            {
                                Name = "Tür “rot”",
                                Position = new Vector3(0, 0, 1),
                                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
                                Scale = new Vector3(2, 1, 2),
                                Shape = new ObjectShapeParameters { ProfileHollow = 2500, PathTwist = -30 },
                                Flexible = new ObjectFlexible(1, 2, 0.3f, 0, Vector3.UnitZ, 2),
                                Light = new ObjectLight(255, 128, 0, 200, 10, 0, 0.75f),
                                Faces = [face, face],
                                Materials = [new BlueprintFaceMaterial(1, LegacyMaterial.Default with { SpecularExponent = 7 })],
                                Physics = new ObjectPhysicsChange(ObjectPhysicsShapeType.ConvexHull, 1000, 0.6f, 0.5f, 1),
                                NextOwner = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify,
                            },
                            new BlueprintPart { Name = "Child", Position = new Vector3(2, 0, 0), Scale = new Vector3(1), ClickAction = ObjectClickAction.Sit },
                        ],
                    },
                ],
            };
        }

        [Fact]
        public void AFileComesBackAsItWas()
        {
            var text = Example().Write();
            var read = ObjectBlueprint.Read(text);
            Assert.Equal(text, read.Write());
            var root = read.Objects[0].Parts[0];
            var expected = Example().Objects[0].Parts[0];
            Assert.True(read.Objects[0].Phantom);
            Assert.Equal((expected.Name, expected.Rotation, expected.Shape, expected.Flexible, expected.Light), (root.Name, root.Rotation, root.Shape, root.Flexible, root.Light));
            Assert.Equal(expected.Faces, root.Faces);
            Assert.Equal(expected.Materials, root.Materials);
            Assert.Equal((expected.Physics, expected.NextOwner), (root.Physics, root.NextOwner));
        }

        [Fact]
        public void PlacesChildrenByTheTurnedRoot()
        {
            var parts = Example().Objects[0].Parts;
            var (position, _) = ObjectBlueprint.Place(parts[0], parts[1]);
            Assert.True(Vector3.Distance(new Vector3(0, 2, 1), position) < 1e-4f);
            var box = Example().Bounds();
            Assert.Equal(0, box.Low.Z, 3);
            Assert.Equal(2.5, box.High.Y, 3);
            Assert.Equal(1, box.Size.X, 3);
        }

        public static TheoryData<string, Func<BlueprintPart, BlueprintPart>> BadParts => new()
        {
            { "size", static part => part with { Scale = new Vector3(65, 1, 1) } },
            { "place", static part => part with { Position = new Vector3(1000, 0, 0) } },
            { "rotation", static part => part with { Rotation = default } },
            { "mesh", static part => part with { Sculpt = new ObjectSculpt(Guid.NewGuid(), 5) } },
            { "face", static part => part with { PbrMaterials = [new BlueprintFacePbr(0, Guid.NewGuid())] } },
        };

        [Theory]
        [MemberData(nameof(BadParts))]
        public void RefusesAPartThatCannotBeBuilt(string what, Func<BlueprintPart, BlueprintPart> spoil)
        {
            var text = new ObjectBlueprint { Objects = [new BlueprintObject { Parts = [spoil(new BlueprintPart { Name = what })] }] }.Write();
            Assert.Throws<BlueprintException>(() => ObjectBlueprint.Read(text));
        }

        [Theory]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("[1]")]
        [InlineData("{\"Format\":\"LibFopSLop objects\",\"Version\":2,\"Objects\":[]}")]
        [InlineData("{\"Format\":\"LibFopSLop objects\",\"Version\":1,\"Objects\":null}")]
        [InlineData("{\"Format\":\"LibFopSLop objects\",\"Version\":1,\"Objects\":[null]}")]
        [InlineData("{\"Format\":\"LibFopSLop objects\",\"Version\":1,\"Objects\":[{\"Parts\":[{\"Shape\":null}]}]}")]
        [InlineData("{\"Format\":\"LibFopSLop objects\",\"Version\":1,\"Objects\":[{\"Parts\":[{\"Position\":[1,2]}]}]}")]
        public void RefusesOtherFiles(string text)
        {
            Assert.Throws<BlueprintException>(() => ObjectBlueprint.Read(text));
        }
    }
}
