using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>Wavefront OBJ with its material library. The format has no axes; y is taken as up, as exporters write it.</summary>
    internal static class ObjModelReader
    {
        public static ImportedModel Read(string name, string text, ModelFiles files)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var coordinates = new List<Vector2>();
            var materials = new List<ImportedMaterial>();
            var materialIndices = new Dictionary<string, int>(StringComparer.Ordinal);
            var meshes = new List<ImportedMesh>();
            var faces = new Dictionary<int, ModelFaceBuilder>();
            var meshName = name;
            var material = -1;
            var corners = new List<ModelCorner>();
            foreach (var line in Lines(text))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                var rest = line[parts[0].Length..].Trim();
                switch (parts[0])
                {
                    case "v":
                        positions.Add(new Vector3(Number(parts[1]), -Number(parts[3]), Number(parts[2])));
                        break;
                    case "vn":
                        normals.Add(Unit(new Vector3(Number(parts[1]), -Number(parts[3]), Number(parts[2]))));
                        break;
                    case "vt":
                        coordinates.Add(new Vector2(Number(parts[1]), parts.Length > 2 ? Number(parts[2]) : 0));
                        break;
                    case "o" or "g":
                        Finish();
                        meshName = rest;
                        break;
                    case "mtllib":
                        ReadMaterials(rest, files, materials, materialIndices);
                        break;
                    case "usemtl":
                        if (materialIndices.TryGetValue(rest, out material) == false)
                        {
                            material = materials.Count;
                            materialIndices[rest] = material;
                            materials.Add(new ImportedMaterial(rest, Vector4.One));
                        }

                        break;
                    case "f":
                        corners.Clear();
                        foreach (var part in parts.AsSpan(1))
                        {
                            corners.Add(Corner(part));
                        }

                        if (material < 0)
                        {
                            material = materials.Count;
                            materials.Add(ImportedMaterial.Default);
                        }

                        if (faces.TryGetValue(material, out var face) == false)
                        {
                            face = new ModelFaceBuilder(material);
                            faces[material] = face;
                        }

                        for (var index = 2; index < corners.Count; index++)
                        {
                            face.AddTriangle(corners[0], corners[index - 1], corners[index]);
                        }

                        break;
                }
            }

            Finish();
            return new ImportedModel(name, materials, meshes, [.. meshes.Select(static (mesh, index) => new ImportedInstance(index, mesh.Name, Matrix4x4.Identity))]);

            void Finish()
            {
                var built = faces.Values.SelectMany(static face => face.Build()).ToArray();
                if (built.Length > 0)
                {
                    meshes.Add(new ImportedMesh(meshName, new ModelGeometry(built)));
                }

                faces.Clear();
            }

            ModelCorner Corner(string part)
            {
                var fields = part.Split('/');
                return new ModelCorner(
                    Pick(positions, fields[0])!.Value,
                    fields.Length > 2 ? Pick(normals, fields[2]) ?? Vector3.Zero : Vector3.Zero,
                    fields.Length > 1 ? Pick(coordinates, fields[1]) ?? Vector2.Zero : Vector2.Zero);
            }
        }

        /// <summary>Indices count from 1, or backwards from the last one read when negative.</summary>
        private static T? Pick<T>(List<T> items, string field) where T : struct
        {
            if (field.Length == 0)
            {
                return null;
            }

            var index = int.Parse(field, CultureInfo.InvariantCulture);
            return items[index < 0 ? items.Count + index : index - 1];
        }

        private static void ReadMaterials(string file, ModelFiles files, List<ImportedMaterial> materials, Dictionary<string, int> indices)
        {
            if (files.Read(file) is not { } bytes)
            {
                return;
            }

            var current = -1;
            foreach (var line in Lines(System.Text.Encoding.UTF8.GetString(bytes)))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                var rest = line[parts[0].Length..].Trim();
                if (parts[0] == "newmtl")
                {
                    current = materials.Count;
                    indices[rest] = current;
                    materials.Add(new ImportedMaterial(rest, Vector4.One));
                    continue;
                }

                if (current < 0)
                {
                    continue;
                }

                var material = materials[current];
                switch (parts[0])
                {
                    case "Kd" when parts.Length >= 4:
                        materials[current] = material with { Color = new Vector4(Number(parts[1]), Number(parts[2]), Number(parts[3]), material.Color.W) };
                        break;
                    case "d":
                        materials[current] = material with { Color = material.Color with { W = Number(parts[^1]) } };
                        break;
                    case "Tr":
                        materials[current] = material with { Color = material.Color with { W = 1 - Number(parts[1]) } };
                        break;
                    case "map_Kd":
                        // Options may stand before the name, which may hold spaces itself.
                        var image = rest.StartsWith('-') ? parts[^1] : rest;
                        materials[current] = material with { ImageName = Path.GetFileName(image), Image = files.Read(image) };
                        break;
                }
            }
        }

        /// <summary>Lines without comments, with continued lines joined.</summary>
        private static IEnumerable<string> Lines(string text)
        {
            var pending = string.Empty;
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                var comment = line.IndexOf('#');
                line = pending + (comment < 0 ? line : line[..comment]).Trim();
                if (line.EndsWith('\\'))
                {
                    pending = line[..^1] + " ";
                    continue;
                }

                pending = string.Empty;
                if (line.Length > 0)
                {
                    yield return line;
                }
            }
        }

        private static Vector3 Unit(Vector3 value)
        {
            return value.LengthSquared() > 0 ? Vector3.Normalize(value) : Vector3.Zero;
        }

        private static float Number(string text)
        {
            return float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
