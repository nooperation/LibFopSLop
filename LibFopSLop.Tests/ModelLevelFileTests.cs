using System.Numerics;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Tests
{
    public sealed class ModelLevelFileTests
    {
        [Fact]
        public void LevelsAndPhysicsComeFromTheFilesByName()
        {
            var model = Model(["wood"], ("wall", 4), ("roof", 4));
            // In another order, and with names that say the level.
            var built = ModelBuilder.Build(model, new ModelBuildOptions
            {
                MediumFile = Model(["wood"], ("roof_LOD2", 3), ("wall_LOD2", 2)),
                LowFile = Model(["wood"], ("roof", 2), ("wall", 1)),
                LowestFile = Model(["wood"], ("Roof_lod0", 1), ("Wall_lod0", 1)),
                PhysicsFile = Model(["other"], ("roof_PHYS", 1), ("wall_PHYS", 2)),
                Physics = ModelPhysicsKind.FileTriangles,
            });

            Assert.Empty(built.Notes);
            Assert.Equal([12 * 8, 12 * 5, 12 * 3, 12 * 2], built.Triangles);
            var wall = built.Meshes.Single(static mesh => mesh.Name == "wall");
            Assert.Equal([48, 24, 12, 12], new[] { wall.High, wall.Medium, wall.Low, wall.Lowest }.Select(static level => level.TriangleCount));
            Assert.Equal(24, wall.Physics.Triangles!.TriangleCount);
            Assert.Empty(wall.Physics.Hulls);
        }

        [Fact]
        public void NamelessPartsGoByTheirOrderAndHullsFollowThePieces()
        {
            var built = ModelBuilder.Build(Model(["a"], ("x", 4), ("y", 4)), new ModelBuildOptions
            {
                PhysicsFile = Model(["a"], ("p", 1), ("q", 3)),
                Physics = ModelPhysicsKind.FileHulls,
            });

            Assert.Equal([1, 3], built.Meshes.Select(static mesh => mesh.Physics.Hulls.Count));
            Assert.All(built.Meshes, static mesh => Assert.Null(mesh.Physics.Triangles));
        }

        [Fact]
        public void ALevelIsTurnedLikeTheModelAndStretchedToItsSize()
        {
            var model = Model(["a"], ("box", 2));
            // The same boxes lying down, half as large and elsewhere, stood up by their placement.
            var turn = Matrix4x4.CreateRotationX(MathF.PI / 2);
            Assert.True(Matrix4x4.Invert(turn, out var back));
            var lying = new ImportedModel("low", model.Materials,
                [new ImportedMesh("box", ModelBuilder.Bake(model.Meshes[0].Geometry, back))],
                [new ImportedInstance(0, "box", turn * Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(9, 9, 9))]);
            var mesh = Assert.Single(ModelBuilder.Build(model, new ModelBuildOptions { LowestFile = lying }).Meshes);

            var pairs = mesh.High.Faces[0].Positions.Zip(mesh.Lowest.Faces[0].Positions);
            Assert.All(pairs, static pair => Assert.True(Vector3.Distance(pair.First, pair.Second) < 1e-4f, $"{pair.First} became {pair.Second}."));
        }

        [Fact]
        public void FacesKeepTheOrderOfTheFullModel()
        {
            var model = Faces("red", "green", "blue");
            var low = Assert.Single(ModelBuilder.Build(model, new ModelBuildOptions { LowFile = Faces("blue", "red") }).Meshes).Low;

            // "green" has no triangles in the low level, and "blue", first in its file, is last again.
            Assert.Equal([12, 0, 12], low.Faces.Select(static face => face.TriangleCount));
            Assert.Equal([0, 1, 2], low.Faces.Select(static face => face.Material));

            var error = Assert.Throws<ModelImportException>(() => ModelBuilder.Build(model, new ModelBuildOptions { LowFile = Faces("red", "gold") }));
            Assert.Contains("gold", error.Message);

            var renamed = ModelBuilder.Build(model, new ModelBuildOptions { MediumShare = 1, LowFile = Faces("one", "two", "three") });
            Assert.Contains("order", Assert.Single(renamed.Notes));
            Assert.Equal([12, 12, 12], renamed.Meshes[0].Low.Faces.Select(static face => face.TriangleCount));
        }

        [Fact]
        public void PartsWithoutAMatchAreMadeAndNamed()
        {
            var model = Model(["a"], ("wall", 4), ("roof", 4), ("door", 4));
            var built = ModelBuilder.Build(model, new ModelBuildOptions
            {
                MediumFile = Model(["a"], ("wall", 5), ("chimney", 1)),
                PhysicsFile = Model(["a"], ("wall_PHYS", 1), ("default_physics_shape", 2)),
                Physics = ModelPhysicsKind.FileTriangles,
            });

            Assert.Equal([24, 12, 24], new[] { "roof", "wall", "door" }.Select(name => built.Meshes.Single(mesh => mesh.Name == name).Physics.Triangles!.TriangleCount));
            Assert.Contains(built.Notes, static note => note.Contains("\"roof\", \"door\""));
            Assert.Contains(built.Notes, static note => note.Contains("\"chimney\""));
            Assert.Equal(2, built.Notes.Count);

            // A level heavier than the one above it is allowed but said.
            var heavier = ModelBuilder.Build(Model(["a"], ("wall", 1)), new ModelBuildOptions { MediumFile = Model(["a"], ("wall", 5)) });
            Assert.Contains("more vertices", Assert.Single(heavier.Notes));
        }

        [Fact]
        public void AFlatModelTakesAThickPhysicsShape()
        {
            var face = new ModelFace([Vector3.Zero, new(4, 0, 0), new(0, 4, 0), new(4, 4, 0)],
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], new Vector2[4], [0, 1, 2, 1, 3, 2]);
            var flat = Model(["a"], ("floor", 1)) with { Meshes = [new ImportedMesh("floor", new ModelGeometry([face]))] };
            var physics = ModelBuilder.Build(flat, new ModelBuildOptions { PhysicsFile = Model(["a"], ("floor", 1)), Physics = ModelPhysicsKind.FileTriangles })
                .Meshes[0].Physics.Triangles!;

            var (minimum, maximum) = physics.Bounds();
            Assert.True(Vector3.Distance(maximum - minimum, Vector3.One) < 1e-4f, $"{maximum - minimum}");
            Assert.All(physics.Faces[0].Normals, static normal => Assert.True(float.IsFinite(normal.X + normal.Y + normal.Z)));
        }

        /// <summary>Parts made of a number of separate boxes, twelve triangles each.</summary>
        private static ImportedModel Model(string[] materials, params (string Name, int Boxes)[] parts)
        {
            return new ImportedModel("model", [.. materials.Select(static name => new ImportedMaterial(name, Vector4.One))],
                [.. parts.Select(static part => new ImportedMesh(part.Name, Boxes(part.Boxes, 0)))],
                [.. parts.Select(static (part, index) => new ImportedInstance(index, part.Name, Matrix4x4.CreateTranslation(0, index * 5, 0)))]);
        }

        private static ImportedModel Faces(params string[] materials)
        {
            return new ImportedModel("model", [.. materials.Select(static name => new ImportedMaterial(name, Vector4.One))],
                [new ImportedMesh("thing", new ModelGeometry([.. materials.Select(static (_, index) => Boxes(1, index).Faces[0])]))],
                [new ImportedInstance(0, "thing", Matrix4x4.Identity)]);
        }

        private static ModelGeometry Boxes(int count, int material)
        {
            var positions = new List<Vector3>();
            var indices = new List<int>();
            int[] corners = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
            for (var box = 0; box < count; box++)
            {
                indices.AddRange(corners.Select(corner => corner + (box * 8)));
                for (var corner = 0; corner < 8; corner++)
                {
                    positions.Add(new Vector3((corner & 1) + (box * 2), (corner >> 1) & 1, corner >> 2));
                }
            }

            return new ModelGeometry([new ModelFace([.. positions], [.. positions.Select(static position => Vector3.Normalize(position + new Vector3(0.1f, 0.2f, 0.3f)))],
                new Vector2[positions.Count], [.. indices]) { Material = material }]);
        }
    }
}
