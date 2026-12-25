using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Rigged model files, written as mesh assets and bent by the skinning that draws the grid's own rigged meshes.</summary>
public sealed class RiggedModelTests : IDisposable
{
    private const int FirstVolume = 6;

    private static readonly SecondLifeSkeleton s_skeleton = SecondLifeSkeleton.LoadDefault();

    // Joints where no avatar has them by itself, standing as an avatar does: looking along +x, left at +y.
    private static readonly (string Name, string? Parent, Vector3 Place)[] s_joints =
    [
        ("mPelvis", null, new(0, 0, 1.2f)),
        ("mTorso", "mPelvis", new(0.02f, 0, 1.4f)),
        ("mChest", "mTorso", new(0, 0, 1.6f)),
        ("mShoulderLeft", "mChest", new(0, 0.2f, 1.8f)),
        ("mElbowLeft", "mShoulderLeft", new(0.03f, 0.5f, 1.8f)),
        ("mShoulderRight", "mChest", new(0, -0.2f, 1.8f)),
        ("PELVIS", "mPelvis", new(0.01f, 0, 1.15f)),
    ];

    // Three corners at each joint, moved by it alone, and one between elbow and shoulder.
    private static readonly (Vector3 Place, (int Joint, float Share)[] Shares)[] s_corners =
    [
        .. s_joints.SelectMany(static (joint, index) => new Vector3[] { new(0.1f, 0, 0), new(0, 0.1f, 0.02f), new(0, 0, 0.1f) }
            .Select(offset => (joint.Place + offset, new[] { (index, 1f) }))),
        (new Vector3(0.1f, 0.35f, 1.8f), [(3, 0.25f), (4, 0.75f)]),
        (new Vector3(0, 0.35f, 1.9f), [(3, 0.5f), (4, 0.5f)]),
        (new Vector3(0, 0.36f, 1.7f), [(3, 0.5f), (4, 0.5f)]),
    ];

    private readonly string _folder = Directory.CreateTempSubdirectory("libfopslop-rigged-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(0.01f, false)]
    [InlineData(1f, true)]
    public void AGltfShapeFollowsTheBones(float unit, bool looksForward)
    {
        // As modelling programs write it: y up, bones turned along themselves, and an armature that scales everything.
        var model = Load("figure.gltf", Gltf(unit, looksForward, posed: Matrix4x4.Identity));
        var skin = Bend(model, new ModelBuildOptions { JointPositions = true }, Quaternion.Identity, static corner => corner.Place);

        Assert.Equal(s_joints.Select(static joint => joint.Name), skin.JointNames);
        Assert.Equal(looksForward, model.Notes.Any(static note => note.Contains("was turned")));

        // The elbow bends: what it holds turns about it, and the rest stays.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.8f);
        Bend(model, new ModelBuildOptions { JointPositions = true }, turn, corner =>
        {
            var share = corner.Shares.Where(static share => share.Joint == 4).Sum(static share => share.Share);
            var bent = Vector3.Transform(corner.Place - s_joints[4].Place, turn) + s_joints[4].Place;
            return Vector3.Lerp(corner.Place, bent, share);
        });
    }

    [Fact]
    public void AGltfShapeBoundInAnotherPoseStandsAsTheFileShowsIt()
    {
        // The file's elbow is turned since the shape was bound.
        var turn = Matrix4x4.CreateFromAxisAngle(Vector3.UnitX, 0.6f);
        var model = Load("posed.gltf", Gltf(1, false, turn));
        Bend(model, new ModelBuildOptions { JointPositions = true }, Quaternion.Identity, corner =>
        {
            var share = corner.Shares.Where(static share => share.Joint == 4).Sum(static share => share.Share);
            var bent = Vector3.Transform(corner.Place - s_joints[4].Place, turn) + s_joints[4].Place;
            return Vector3.Lerp(corner.Place, bent, share);
        });
    }

    [Theory]
    [InlineData("Z_UP", false)]
    [InlineData("Z_UP", true)]
    [InlineData("Y_UP", true)]
    public void AColladaShapeFollowsTheBones(string up, bool twisted)
    {
        var model = Load("figure.dae", Collada(up, twisted));
        Bend(model, new ModelBuildOptions { JointPositions = true }, Quaternion.Identity, static corner => corner.Place);
        var joints = model.Meshes.Single(static mesh => mesh.Skin is not null).Skin!.Joints;
        var elbow = joints.Single(static joint => joint.Name == "mElbowLeft");
        Assert.True(Vector3.Distance(new Vector3(0.03f, 0.3f, 0), elbow.Position) < 1e-4f, $"{elbow.Position}");
    }

    [Fact]
    public void BonesCanBeLeftOutAndUnknownOnesGoWithTheirParents()
    {
        var text = Gltf(1, false, Matrix4x4.Identity).Replace("mElbowLeft", "Skirt.001");
        var model = Load("skirt.gltf", text);
        Assert.Contains(model.Notes, static note => note.StartsWith("1 of 7 bones", StringComparison.Ordinal));
        var skin = Bend(model, new ModelBuildOptions(), null, static corner => corner.Place);
        Assert.DoesNotContain("Skirt.001", skin.JointNames);
        Assert.Null(skin.AltInverseBindMatrices);

        var plain = SecondLifeAssetMeshDecoder.DecodeMesh(MeshAssetWriter.Write(ModelBuilder.Build(model, new ModelBuildOptions { Skin = false }).Meshes[0]), 3);
        Assert.Null(plain.Skin);

        var stranger = Load("machine.gltf", System.Text.RegularExpressions.Regex.Replace(text, "\"m[A-Z][A-Za-z]+\"|\"PELVIS\"", "\"crank\""));
        Assert.All(stranger.Meshes, static mesh => Assert.Null(mesh.Skin));
        Assert.Contains(stranger.Notes, static note => note.Contains("does not have"));
    }

    [Fact]
    public void LevelsOfTheirOwnUseTheSameJoints()
    {
        var model = Load("figure.gltf", Gltf(1, false, Matrix4x4.Identity));
        // One level is rigged with its joints in another order; the other is not rigged at all.
        var rigged = model.Meshes.Single(static mesh => mesh.Skin is not null);
        var backwards = rigged.Skin!.Joints.Reverse().ToArray();
        var numbers = Enumerable.Range(0, backwards.Length).Reverse().ToArray();
        var low = Swap(rigged with
        {
            Skin = new ImportedSkin(backwards),
            Geometry = new ModelGeometry([.. rigged.Geometry.Faces.Select(face => face with { Weights = [.. face.Weights!.Select(weights => weights.Renumber(numbers))] })]),
        });
        var lowest = Swap(new ImportedMesh(rigged.Name, new ModelGeometry([.. rigged.Geometry.Faces.Select(static face => face with { Weights = null })])));
        var mesh = Assert.Single(ModelBuilder.Build(model, new ModelBuildOptions { LowFile = low, LowestFile = lowest }).Meshes);

        foreach (var level in new[] { mesh.Medium, mesh.Low, mesh.Lowest })
        {
            foreach (var (position, weights) in level.Faces[0].Positions.Zip(level.Faces[0].Weights!))
            {
                var full = mesh.High.Faces[0];
                var same = full.Weights![Array.FindIndex(full.Positions, other => Vector3.Distance(other, position) < 1e-4f)];
                for (var index = 0; index < ModelWeights.Maximum; index++)
                {
                    Assert.Equal(same[index].Share, weights[index].Share, 1e-4f);
                    Assert.True(same[index].Share <= 0 || same[index].Share == same[(index + 1) % 4].Share || same[index].Joint == weights[index].Joint);
                }
            }
        }

        ImportedModel Swap(ImportedMesh other)
        {
            return model with { Meshes = [.. model.Meshes.Select(each => ReferenceEquals(each, rigged) ? other : each)] };
        }
    }

    [Fact]
    public void MoreThanAMeshMayHaveLeavesOutTheIdleJoints()
    {
        var joints = Enumerable.Range(0, 130).Select(static index => new ImportedJoint($"joint {index}", Matrix4x4.Identity, Vector3.Zero)).ToArray();
        // Every other joint moves a corner.
        var corners = Enumerable.Range(0, 66).Select(static index => new Vector3(index % 3, index / 3, index % 2)).ToArray();
        var face = new ModelFace(corners, [.. corners.Select(static _ => Vector3.UnitZ)], new Vector2[corners.Length], [.. Enumerable.Range(0, corners.Length)])
        {
            Weights = [.. corners.Select(static (_, index) => ModelWeights.From([(Math.Min(index * 2, 129), 1f)]))],
        };
        var model = new ImportedModel("many", [ImportedMaterial.Default],
            [new ImportedMesh("many", new ModelGeometry([face])) { Skin = new ImportedSkin(joints) }], [new ImportedInstance(0, "many", Matrix4x4.Identity)]);
        var built = ModelBuilder.Build(model, new ModelBuildOptions());

        Assert.Empty(built.Notes);
        var mesh = Assert.Single(built.Meshes);
        Assert.Equal(ModelSkin.MaximumJoints, mesh.Skin!.Joints.Count);
        Assert.Equal(face.Weights!.Select(weights => joints[weights.First].Name), mesh.High.Faces[0].Weights!.Select(weights => mesh.Skin.Joints[weights.First].Name));
    }

    /// <summary>
    /// Writes the model, reads the asset back, puts it on an avatar with the elbow turned, and compares every corner. The
    /// avatar has its joints where the asset moves them, or, without a turn, at their standard places.
    /// </summary>
    private static WorldMeshSkin Bend(ImportedModel model, ModelBuildOptions options, Quaternion? elbow, Func<(Vector3 Place, (int Joint, float Share)[] Shares), Vector3> expected)
    {
        var mesh = Assert.Single(ModelBuilder.Build(model, options).Meshes);
        var decoded = SecondLifeAssetMeshDecoder.DecodeMesh(MeshAssetWriter.Write(mesh), 3);
        var skin = Assert.IsType<WorldMeshSkin>(decoded.Skin);
        var weights = Assert.IsType<WorldMeshSkinWeights>(decoded.SkinWeights);
        var positions = s_skeleton.Bones.Select(static bone => bone.Position).ToArray();
        var turns = s_skeleton.Bones.Select(static bone => bone.RestRotation).ToArray();
        if (elbow is null)
        {
            return skin;
        }

        for (var index = 0; index < skin.JointNames.Length; index++)
        {
            positions[s_skeleton.IndexOf(skin.JointNames[index])] = skin.AltInverseBindMatrices![index].Translation;
        }

        turns[s_skeleton.IndexOf("mElbowLeft")] = Matrix4x4.CreateFromQuaternion(elbow.Value);
        var palette = WorldMeshSkinPalette.Build(s_skeleton, skin, s_skeleton.CreatePose(positionOverrides: positions, rotationOverrides: turns));
        var bent = decoded.Positions.Select((position, vertex) =>
        {
            var place = Vector3.Transform(position, skin.BindShapeMatrix);
            var result = Vector3.Zero;
            var total = 0f;
            for (var index = 0; index < 4; index++)
            {
                var share = weights.Weights[vertex][index];
                result += Vector3.Transform(place, palette[weights.JointIndices[(vertex * 4) + index]]) * share;
                total += share;
            }

            return result / total;
        }).ToArray();
        foreach (var corner in s_corners)
        {
            var wanted = expected(corner);
            Assert.True(bent.Any(position => Vector3.Distance(position, wanted) < 2e-3f), $"Nothing at {wanted} ({corner.Place}); nearest {bent.MinBy(position => Vector3.Distance(position, wanted))}.");
        }

        return skin;
    }

    private ImportedModel Load(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return ModelImporter.Load(path);
    }

    private static string Gltf(float unit, bool looksForward, Matrix4x4 posed)
    {
        // From an avatar's axes to the file's: z up to y up, and looking along +z when the program thinks that is forward.
        var toFile = (looksForward ? new Matrix4x4(0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1) : Matrix4x4.Identity) * Matrix4x4.CreateRotationX(-MathF.PI / 2);
        var armature = Matrix4x4.CreateScale(unit) * Matrix4x4.CreateRotationY(0.3f);
        Matrix4x4.Invert(armature, out var armatureBack);
        var binds = s_joints.Select((joint, index) => Matrix4x4.CreateFromYawPitchRoll(index * 0.7f, 0.4f, 1.1f) * Matrix4x4.CreateTranslation(joint.Place) * toFile).ToArray();
        var rests = s_joints.Select((joint, index) => index != 4 || posed.IsIdentity ? binds[index]
            : Matrix4x4.CreateFromYawPitchRoll(index * 0.7f, 0.4f, 1.1f) * posed * Matrix4x4.CreateTranslation(joint.Place) * toFile).ToArray();
        var nodes = new List<object>
        {
            new { name = "Armature", matrix = Columns(armature), children = new[] { 1, s_joints.Length + 1 } },
        };
        for (var index = 0; index < s_joints.Length; index++)
        {
            // The armature's own scale and turn are undone for the bones below it, so that the joints stand where binds says.
            var parent = Array.FindIndex(s_joints, joint => joint.Name == s_joints[index].Parent);
            Matrix4x4.Invert(parent < 0 ? armature : rests[parent], out var above);
            var children = Enumerable.Range(0, s_joints.Length).Where(child => s_joints[child].Parent == s_joints[index].Name).Select(static child => child + 1).ToArray();
            nodes.Add(children.Length > 0 ? new { name = s_joints[index].Name, matrix = Columns(rests[index] * above), children } : new { name = s_joints[index].Name, matrix = Columns(rests[index] * above) });
        }

        nodes.Add(new { name = "figure", mesh = 0, skin = 0 });
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        {
            // The shape is stored in the armature's own units.
            foreach (var corner in s_corners)
            {
                Put(writer, Vector3.Transform(Vector3.Transform(corner.Place, toFile), armatureBack));
            }

            foreach (var corner in s_corners)
            {
                for (var index = 0; index < 4; index++)
                {
                    writer.Write((byte)(index < corner.Shares.Length ? corner.Shares[index].Joint : 0));
                }
            }

            foreach (var corner in s_corners)
            {
                for (var index = 0; index < 4; index++)
                {
                    writer.Write(index < corner.Shares.Length ? corner.Shares[index].Share : 0f);
                }
            }

            foreach (var bind in binds)
            {
                Matrix4x4.Invert(bind, out var inverse);
                foreach (var value in Columns(armature * inverse))
                {
                    writer.Write(value);
                }
            }
        }

        var count = s_corners.Length;
        int[] sizes = [count * 12, count * 4, count * 16, s_joints.Length * 64];
        var views = sizes.Select((size, index) => new { buffer = 0, byteOffset = sizes[..index].Sum(), byteLength = size });
        return JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { byteLength = data.Length, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(data.ToArray()) } },
            bufferViews = views,
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count, type = "VEC3" },
                new { bufferView = 1, componentType = 5121, count, type = "VEC4" },
                new { bufferView = 2, componentType = 5126, count, type = "VEC4" },
                new { bufferView = 3, componentType = 5126, count = s_joints.Length, type = "MAT4" },
            },
            meshes = new[] { new { name = "figure", primitives = new[] { new { attributes = new { POSITION = 0, JOINTS_0 = 1, WEIGHTS_0 = 2 } } } } },
            skins = new[] { new { joints = Enumerable.Range(1, s_joints.Length), inverseBindMatrices = 3 } },
            nodes,
            scenes = new[] { new { nodes = new[] { 0 } } },
            scene = 0,
        });

        static void Put(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }

        static float[] Columns(Matrix4x4 m)
        {
            return [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        }
    }

    private static string Collada(string up, bool twisted)
    {
        var toFile = up == "Y_UP" ? Matrix4x4.CreateRotationX(-MathF.PI / 2) : Matrix4x4.Identity;
        // Files made for Second Life size the volumes as the skeleton does; a general program knows nothing of that.
        var binds = s_joints.Select((joint, index) =>
        {
            var bone = s_skeleton.Bones[s_skeleton.IndexOf(joint.Name)];
            var own = twisted ? Matrix4x4.CreateFromYawPitchRoll(index * 0.7f, 0.4f, 1.1f)
                : index >= FirstVolume ? Matrix4x4.CreateScale(bone.Scale) * bone.RestRotation : Matrix4x4.Identity;
            return own * Matrix4x4.CreateTranslation(joint.Place) * toFile;
        }).ToArray();
        var bindShape = Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(0, 0, 0.5f);
        Matrix4x4.Invert(bindShape, out var bindShapeBack);
        var positions = string.Join(' ', s_corners.Select(corner => Text(Vector3.Transform(Vector3.Transform(corner.Place, toFile), bindShapeBack))));
        var inverses = string.Join(' ', binds.Select(static bind =>
        {
            Matrix4x4.Invert(bind, out var inverse);
            return Rows(inverse);
        }));
        var shares = s_corners.SelectMany(static corner => corner.Shares).Select(static share => share.Share).ToArray();
        var next = 0;
        return $"""
            <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
              <asset><unit meter="1"/><up_axis>{up}</up_axis></asset>
              <library_geometries><geometry id="g" name="figure"><mesh>
                <source id="p"><float_array id="pa" count="{s_corners.Length * 3}">{positions}</float_array>
                  <technique_common><accessor source="#pa" count="{s_corners.Length}" stride="3"/></technique_common></source>
                <vertices id="v"><input semantic="POSITION" source="#p"/></vertices>
                <triangles count="{s_corners.Length / 3}"><input semantic="VERTEX" source="#v" offset="0"/><p>{string.Join(' ', Enumerable.Range(0, s_corners.Length))}</p></triangles>
              </mesh></geometry></library_geometries>
              <library_controllers><controller id="c"><skin source="#g">
                <bind_shape_matrix>{Rows(bindShape)}</bind_shape_matrix>
                <source id="j"><Name_array id="ja" count="{s_joints.Length}">{string.Join(' ', s_joints.Select(static joint => joint.Name))}</Name_array></source>
                <source id="i"><float_array id="ia" count="{s_joints.Length * 16}">{inverses}</float_array></source>
                <source id="w"><float_array id="wa" count="{shares.Length}">{string.Join(' ', shares.Select(Number))}</float_array></source>
                <joints><input semantic="JOINT" source="#j"/><input semantic="INV_BIND_MATRIX" source="#i"/></joints>
                <vertex_weights count="{s_corners.Length}"><input semantic="JOINT" source="#j" offset="0"/><input semantic="WEIGHT" source="#w" offset="1"/>
                  <vcount>{string.Join(' ', s_corners.Select(static corner => corner.Shares.Length))}</vcount>
                  <v>{string.Join(' ', s_corners.SelectMany(static corner => corner.Shares).Select(share => $"{share.Joint} {next++}"))}</v></vertex_weights>
              </skin></controller></library_controllers>
              <library_visual_scenes><visual_scene id="s">{Node(0)}
                <node id="figure"><instance_controller url="#c"><skeleton>#n0</skeleton></instance_controller></node></visual_scene></library_visual_scenes>
              <scene><instance_visual_scene url="#s"/></scene>
            </COLLADA>
            """;

        string Node(int index)
        {
            var parent = Array.FindIndex(s_joints, joint => joint.Name == s_joints[index].Parent);
            var place = s_joints[index].Place - (parent < 0 ? Vector3.Zero : s_joints[parent].Place);
            var children = string.Concat(Enumerable.Range(0, s_joints.Length).Where(child => s_joints[child].Parent == s_joints[index].Name).Select(Node));
            return $"<node id=\"n{index}\" sid=\"{s_joints[index].Name}\" type=\"JOINT\"><translate>{Text(place)}</translate>{children}</node>";
        }

        static string Text(Vector3 value)
        {
            return $"{Number(value.X)} {Number(value.Y)} {Number(value.Z)}";
        }

        static string Rows(Matrix4x4 m)
        {
            return string.Join(' ', new[] { m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44 }.Select(Number));
        }

        static string Number(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }

}
