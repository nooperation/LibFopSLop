using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Tests
{
    public sealed class ModelImportTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("libfopslop-models-").FullName;

        public void Dispose()
        {
            Directory.Delete(_folder, recursive: true);
        }

        [Fact]
        public void ObjTurnsYUpIntoZUpAndReadsMaterials()
        {
            Write("look.mtl", "newmtl red\nKd 1 0 0\nd 0.5\nmap_Kd skin.png\nnewmtl plain\nKd 0 1 0\n");
            Write("skin.png", "picture");
            var model = Load("thing.obj", """
                mtllib look.mtl
                v 0 0 0
                v 2 0 0
                v 2 3 0
                v 0 3 0
                vt 0 0
                vt 1 0
                vt 1 1
                vt 0 1
                usemtl red
                f 1/1 2/2 3/3 4/4
                usemtl plain
                f -4 -3 -2
                """);

            var geometry = Assert.Single(model.Meshes).Geometry;
            Assert.Equal((Vector3.Zero, new Vector3(2, 0, 3)), geometry.Bounds());
            Assert.Equal([2, 1], geometry.Faces.Select(static face => face.TriangleCount));
            // Seen from the front, which was +z and is now -y.
            Assert.All(geometry.Faces[0].Normals, static normal => Assert.Equal(-Vector3.UnitY, normal));
            var red = model.Materials[geometry.Faces[0].Material];
            Assert.Equal(new Vector4(1, 0, 0, 0.5f), red.Color);
            Assert.Equal(("skin.png", "picture"), (red.ImageName, Encoding.UTF8.GetString(red.Image!)));
        }

        [Theory]
        [InlineData("../outside.png")]
        [InlineData("..\\outside.png")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("file:///C:/Windows/win.ini")]
        public void AModelOnlyGetsFilesFromItsOwnFolder(string reference)
        {
            var parent = Directory.GetParent(_folder)!.FullName;
            var outside = Path.Combine(parent, "outside.png");
            File.WriteAllText(outside, "private");
            try
            {
                Write("look.mtl", $"newmtl a\nmap_Kd {reference}\n");
                var model = Load("thing.obj", "mtllib look.mtl\nusemtl a\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
                Assert.Null(model.Materials[0].Image);
                Assert.Contains("was not found", Assert.Single(model.Notes));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Fact]
        public void GltfKeepsPlacementsAndFlipsTextureRows()
        {
            // One triangle, placed twice: 2 m up (y), and turned a quarter about the up axis and doubled.
            var data = new byte[36 + 24 + 6];
            Put(data, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0);
            Put(data, 36, 0, 0, 1, 0, 0, 0.25f);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(62), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(64), 2);
            var model = Load("thing.gltf", $$"""
                {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0,1]}],
                "nodes":[{"mesh":0,"name":"high","translation":[0,2,0]},{"mesh":0,"rotation":[0,0.70710678,0,0.70710678],"scale":[2,2,2]}],
                "meshes":[{"name":"tri","primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1},"indices":2,"material":0}]}],
                "materials":[{"name":"m","pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]},"extensions":{"KHR_materials_unlit":{} } }],
                "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC2"},{"bufferView":2,"componentType":5123,"count":3,"type":"SCALAR"}],
                "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":24},{"buffer":0,"byteOffset":60,"byteLength":6}],
                "buffers":[{"byteLength":66,"uri":"data:application/octet-stream;base64,{{Convert.ToBase64String(data)}}"}]}
                """);

            var face = Assert.Single(Assert.Single(model.Meshes).Geometry.Faces);
            Assert.Equal([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ], face.Positions);
            Assert.Equal([new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0.75f)], face.TextureCoordinates);
            Assert.True(model.Materials[0].FullBright);
            Assert.Equal(2, model.Instances.Count);
            Assert.Equal("high", model.Instances[0].Name);
            AssertNear(new Vector3(0, 0, 2), Vector3.Transform(Vector3.Zero, model.Instances[0].Transform));
            // A quarter turn about up takes +x to -z in the file, which is +y here.
            AssertNear(new Vector3(0, 2, 0), Vector3.Transform(Vector3.UnitX, model.Instances[1].Transform));
            AssertNear(new Vector3(0, 0, 2), Vector3.Transform(Vector3.UnitZ, model.Instances[1].Transform));
        }

        [Fact]
        public void PackedGltfWithoutATextPartIsRefusedInWords()
        {
            File.WriteAllBytes(Path.Combine(_folder, "bad.glb"), [0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, 0]);
            Assert.Contains("damaged", Assert.Throws<ModelImportException>(() => ModelImporter.Load(Path.Combine(_folder, "bad.glb"))).Message);
        }

        [Fact]
        public void ColladaAppliesUnitUpAxisAndMaterials()
        {
            Write("wood.png", "grain");
            var model = Load("thing.dae", """
                <?xml version="1.0"?>
                <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
                  <asset><unit meter="0.01" name="centimeter"/><up_axis>Y_UP</up_axis></asset>
                  <library_images><image id="img"><init_from>textures/wood.png</init_from></image></library_images>
                  <library_effects><effect id="fx"><profile_COMMON>
                    <newparam sid="s"><surface type="2D"><init_from>img</init_from></surface></newparam>
                    <newparam sid="t"><sampler2D><source>s</source></sampler2D></newparam>
                    <technique sid="c"><lambert><diffuse><texture texture="t" texcoord="UV"/></diffuse></lambert></technique>
                  </profile_COMMON></effect></library_effects>
                  <library_materials><material id="mat" name="Wood"><instance_effect url="#fx"/></material></library_materials>
                  <library_geometries><geometry id="g" name="board"><mesh>
                    <source id="p"><float_array id="pa" count="12">0 0 0 100 0 0 100 200 0 0 200 0</float_array>
                      <technique_common><accessor source="#pa" count="4" stride="3"/></technique_common></source>
                    <source id="n"><float_array id="na" count="3">0 0 1</float_array>
                      <technique_common><accessor source="#na" count="1" stride="3"/></technique_common></source>
                    <vertices id="v"><input semantic="POSITION" source="#p"/></vertices>
                    <polylist material="slot" count="1"><input semantic="VERTEX" source="#v" offset="0"/><input semantic="NORMAL" source="#n" offset="1"/>
                      <vcount>4</vcount><p>0 0 1 0 2 0 3 0</p></polylist>
                  </mesh></geometry></library_geometries>
                  <library_visual_scenes><visual_scene id="scene"><node name="Board"><translate>0 100 0</translate>
                    <instance_geometry url="#g"><bind_material><technique_common><instance_material symbol="slot" target="#mat"/></technique_common></bind_material></instance_geometry>
                  </node></visual_scene></library_visual_scenes>
                  <scene><instance_visual_scene url="#scene"/></scene>
                </COLLADA>
                """);

            var instance = Assert.Single(model.Instances);
            Assert.Equal("Board", instance.Name);
            AssertNear(new Vector3(0, 0, 1), Vector3.Transform(Vector3.Zero, instance.Transform));
            AssertNear(new Vector3(1, 0, 3), Vector3.Transform(new Vector3(100, 200, 0), instance.Transform));
            var face = Assert.Single(model.Meshes[0].Geometry.Faces);
            Assert.Equal(2, face.TriangleCount);
            Assert.All(face.Normals, static normal => Assert.Equal(Vector3.UnitZ, normal));
            Assert.Equal(("Wood", "wood.png"), (model.Materials[face.Material].Name, model.Materials[face.Material].ImageName));
            Assert.Equal("grain", Encoding.UTF8.GetString(model.Materials[face.Material].Image!));
        }

        [Fact]
        public void ColladaEntitiesAreNotExpanded()
        {
            Write("thing.dae", "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]><COLLADA>&e;</COLLADA>");
            Assert.Throws<ModelImportException>(() => ModelImporter.Load(Path.Combine(_folder, "thing.dae")));
        }

        [Fact]
        public void SimplifyingASphereKeepsItsShape()
        {
            var sphere = Sphere(48, 32);
            var simple = ModelSimplifier.Simplify(sphere, sphere.TriangleCount / 9);

            Assert.InRange(simple.TriangleCount, sphere.TriangleCount / 12, sphere.TriangleCount / 9);
            var radii = simple.Faces.SelectMany(static face => face.Positions).Select(static position => position.Length());
            Assert.All(radii, static radius => Assert.InRange(radius, 0.999f, 1.001f));
            // The middle of every triangle stays close to the surface: no holes torn, no spikes.
            foreach (var face in simple.Faces)
            {
                foreach (var corners in face.Indices.Chunk(3))
                {
                    var middle = (face.Positions[corners[0]] + face.Positions[corners[1]] + face.Positions[corners[2]]) / 3;
                    Assert.InRange(middle.Length(), 0.85f, 1f);
                }
            }

            Assert.Empty(OpenEdges(simple));
        }

        [Fact]
        public void SimplifyingAGridKeepsItsOutlineAndItsMaterials()
        {
            // A flat sheet in two materials: nearly all of it can go, its corners and the line between them cannot.
            var sheet = Sheet(40);
            var simple = ModelSimplifier.Simplify(sheet, 40);

            Assert.InRange(simple.TriangleCount, 4, 40);
            Assert.Equal(sheet.Bounds(), simple.Bounds());
            for (var index = 0; index < 2; index++)
            {
                Assert.Equal(sheet.Faces[index].Material, simple.Faces[index].Material);
                Assert.Equal(new ModelGeometry([sheet.Faces[index]]).Bounds(), new ModelGeometry([simple.Faces[index]]).Bounds());
                Assert.Equal(20f * 40f, Area(simple.Faces[index]), 0.01f);
            }
        }

        [Fact]
        public void ManySeparatePiecesStillReachTheTarget()
        {
            var boxes = Enumerable.Range(0, 100).Select(static index => Box(new Vector3(index * 3, 0, 0), 1 + (index * 0.01f))).ToArray();
            var faces = boxes.SelectMany(static box => box.Faces).ToArray();
            var positions = faces.SelectMany(static face => face.Positions).ToArray();
            var indices = new List<int>();
            var start = 0;
            foreach (var face in faces)
            {
                indices.AddRange(face.Indices.Select(index => index + start));
                start += face.Positions.Length;
            }

            var model = new ModelGeometry([new ModelFace(positions, [.. faces.SelectMany(static face => face.Normals)], new Vector2[positions.Length], [.. indices])]);
            Assert.InRange(ModelSimplifier.Simplify(model, 50).TriangleCount, 4, 50);
        }

        [Fact]
        public void HullsReachAsFarAsTheShapeAndCountItsParts()
        {
            var sphere = Sphere(48, 32).Faces[0].Positions;
            var hull = ModelHulls.Around(sphere);
            Assert.InRange(hull.Length, 20, 32);
            Assert.Equal(sphere.Max(static point => point.Z), hull.Max(static point => point.Z));

            var pair = new ModelGeometry([.. Box(Vector3.Zero, 1).Faces, .. Box(new Vector3(5, 0, 0), 1).Faces]);
            var parts = ModelHulls.AroundParts(pair);
            Assert.Equal([8, 8], parts.Select(static part => part.Count));
        }

        [Fact]
        public void BuildingSplitsManyMaterialsAndBakesMirrors()
        {
            var faces = Enumerable.Range(0, 11).SelectMany(index => Box(new Vector3(index, 0, 0), 0.5f).Faces.Select(face => face with { Material = index })).ToArray();
            var materials = Enumerable.Range(0, 11).Select(static index => new ImportedMaterial($"m{index}", new Vector4(index / 11f, 0, 0, 1))).ToArray();
            var mirrored = Matrix4x4.CreateScale(-1, 1, 1) * Matrix4x4.CreateTranslation(0, 10, 0);
            var source = new ImportedModel("many", materials, [new ImportedMesh("row", new ModelGeometry(faces))],
                [new ImportedInstance(0, "a", Matrix4x4.Identity), new ImportedInstance(0, "b", mirrored)]);
            var built = ModelBuilder.Build(source, new ModelBuildOptions { Scale = 2 });

            Assert.Equal([8, 3, 8, 3], built.Meshes.Select(static mesh => mesh.High.Faces.Count));
            Assert.Equal(4, built.Instances.Count);
            Assert.All(built.Instances, static instance => Assert.True(instance.Scale.X > 0 && instance.Rotation == Quaternion.Identity));
            // Rows from -0.25 to 10.25 and mirrored to -10.25, at twice the size.
            Assert.Equal(41f, built.Size.X, 0.001f);
            Assert.Equal(21f, built.Size.Y, 0.001f);
            foreach (var mesh in built.Meshes)
            {
                Assert.Equal((new Vector3(-0.5f), new Vector3(0.5f)), Rounded(mesh.High.Bounds()));
                Assert.All(mesh.High.Faces, static face => Assert.True(Volume(face) > 0, "The surface was turned inside out."));
            }
        }

        private ImportedModel Load(string name, string text)
        {
            Write(name, text);
            return ModelImporter.Load(Path.Combine(_folder, name));
        }

        private void Write(string name, string text)
        {
            File.WriteAllText(Path.Combine(_folder, name), text);
        }

        internal static ModelGeometry Sphere(int columns, int rows)
        {
            var corners = new List<(Vector3 Position, Vector2 Coordinate)>();
            for (var row = 0; row <= rows; row++)
            {
                for (var column = 0; column <= columns; column++)
                {
                    var (sine, cosine) = MathF.SinCos(MathF.PI * row / rows);
                    // The last column meets the first exactly, as in a file.
                    var (y, x) = MathF.SinCos(MathF.Tau * (column % columns) / columns);
                    sine = row is 0 || row == rows ? 0 : sine;
                    corners.Add((new Vector3(sine * x, sine * y, cosine), new Vector2((float)column / columns, (float)row / rows)));
                }
            }

            var indices = new List<int>();
            for (var row = 0; row < rows; row++)
            {
                for (var column = 0; column < columns; column++)
                {
                    int a = (row * (columns + 1)) + column, b = a + columns + 1;
                    if (row > 0)
                    {
                        indices.AddRange([a, b, a + 1]);
                    }

                    if (row < rows - 1)
                    {
                        indices.AddRange([a + 1, b, b + 1]);
                    }
                }
            }

            var positions = corners.Select(static corner => corner.Position).ToArray();
            return new ModelGeometry([new ModelFace(positions, [.. positions.Select(Vector3.Normalize)], [.. corners.Select(static corner => corner.Coordinate)], [.. indices])]);
        }

        internal static ModelGeometry Box(Vector3 center, float side)
        {
            var corners = ModelHulls.Box(center - new Vector3(side / 2), center + new Vector3(side / 2));
            int[] indices = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
            return new ModelGeometry([new ModelFace(corners, [.. corners.Select(corner => Vector3.Normalize(corner - center))], new Vector2[8], indices)]);
        }

        private static ModelGeometry Sheet(int size)
        {
            var faces = new ModelFace[2];
            for (var half = 0; half < 2; half++)
            {
                var width = size / 2;
                var positions = new List<Vector3>();
                var indices = new List<int>();
                for (var y = 0; y <= size; y++)
                {
                    for (var x = 0; x <= width; x++)
                    {
                        positions.Add(new Vector3((half * width) + x, y, 0));
                        if (x < width && y < size)
                        {
                            var corner = (y * (width + 1)) + x;
                            indices.AddRange([corner, corner + 1, corner + width + 2, corner, corner + width + 2, corner + width + 1]);
                        }
                    }
                }

                faces[half] = new ModelFace([.. positions], [.. positions.Select(static _ => Vector3.UnitZ)],
                    [.. positions.Select(static position => new Vector2(position.X, position.Y))], [.. indices]) { Material = half + 3 };
            }

            return new ModelGeometry(faces);
        }

        private static IEnumerable<(Vector3, Vector3)> OpenEdges(ModelGeometry geometry)
        {
            var edges = new Dictionary<(Vector3, Vector3), int>();
            foreach (var face in geometry.Faces)
            {
                foreach (var corners in face.Indices.Chunk(3))
                {
                    for (var index = 0; index < 3; index++)
                    {
                        Vector3 a = face.Positions[corners[index]], b = face.Positions[corners[(index + 1) % 3]];
                        edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
                        edges[(b, a)] = edges.GetValueOrDefault((b, a)) - 1;
                    }
                }
            }

            return edges.Where(static pair => pair.Value != 0).Select(static pair => pair.Key);
        }

        private static float Area(ModelFace face)
        {
            return face.Indices.Chunk(3).Sum(corners => Vector3.Cross(face.Positions[corners[1]] - face.Positions[corners[0]],
                face.Positions[corners[2]] - face.Positions[corners[0]]).Z / 2);
        }

        private static float Volume(ModelFace face)
        {
            return face.Indices.Chunk(3).Sum(corners => Vector3.Dot(face.Positions[corners[0]], Vector3.Cross(face.Positions[corners[1]], face.Positions[corners[2]])) / 6);
        }

        private static (Vector3, Vector3) Rounded((Vector3 Minimum, Vector3 Maximum) bounds)
        {
            return (Round(bounds.Minimum), Round(bounds.Maximum));

            static Vector3 Round(Vector3 value)
            {
                return new Vector3(MathF.Round(value.X, 4), MathF.Round(value.Y, 4), MathF.Round(value.Z, 4));
            }
        }

        private static void Put(byte[] data, int offset, params ReadOnlySpan<float> values)
        {
            foreach (var value in values)
            {
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
                offset += 4;
            }
        }

        private static void AssertNear(Vector3 expected, Vector3 actual)
        {
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");
        }
    }
}
