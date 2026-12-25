using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Has the simulator weigh and price a model with every kind of physics shape. It unpacks and checks the mesh assets
    /// to do so, which makes this a check of the asset writer. Nothing is uploaded and nothing is charged.
    /// </summary>
    internal static class ModelQuoteChecks
    {
        public static async Task RunAsync(SecondLifeClient client, SecondLifeClient peer, CancellationToken token)
        {
            // The capabilities of the region arrive a moment after the entry.
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            var permission = await client.Uploads.GetMeshUploadPermissionAsync(token);
            var peerPermission = await peer.Uploads.GetMeshUploadPermissionAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "model-quote", first = permission.Status, second = peerPermission.Status }));
            var source = new ImportedModel("libfopslop quote",
                [new ImportedMaterial("red", new Vector4(1, 0, 0, 1)), new ImportedMaterial("blue", new Vector4(0, 0, 1, 1))],
                [new ImportedMesh("ball and box", new ModelGeometry([Ball(Vector3.Zero, 24, 16), Ball(new Vector3(3, 0, 0), 4, 2) with { Material = 1 }]))],
                [new ImportedInstance(0, "first", Matrix4x4.Identity), new ImportedInstance(0, "second", Matrix4x4.CreateTranslation(0, 0, 3))]);
            foreach (var kind in Enum.GetValues<ModelPhysicsKind>())
            {
                var built = ModelBuilder.Build(source, new ModelBuildOptions { Physics = kind, PhysicsFile = source, LowestFile = source, LowFile = source }, token);
                try
                {
                    var quote = await client.Uploads.GetModelQuoteAsync(new ModelUpload(source.Name, built.Meshes, built.Instances, []), token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "model-quote",
                        physics = kind.ToString(),
                        permission = permission.Status,
                        triangles = built.Triangles,
                        quote.MeshBytes,
                        quote.Price,
                        quote.LandImpact,
                        quote.DownloadWeight,
                        quote.PhysicsWeight,
                        quote.ServerWeight,
                        data = Describe(quote.Data),
                    }));
                }
                catch (ModelUploadException refusal)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "model-quote", physics = kind.ToString(), refusal.Code, refusal.Identifier, refusal.Detail }));
                    throw new LiveCheckException("ModelQuoteRefused");
                }
            }
        }

        private static ModelFace Ball(Vector3 center, int columns, int rows)
        {
            var positions = new List<Vector3>();
            var coordinates = new List<Vector2>();
            var indices = new List<int>();
            for (var row = 0; row <= rows; row++)
            {
                for (var column = 0; column <= columns; column++)
                {
                    var (sine, z) = MathF.SinCos(MathF.PI * row / rows);
                    var (y, x) = MathF.SinCos(MathF.Tau * (column % columns) / columns);
                    sine = row == 0 || row == rows ? 0 : sine;
                    positions.Add(center + new Vector3(sine * x, sine * y, z));
                    coordinates.Add(new Vector2((float)column / columns, (float)row / rows));
                    if (row < rows && column < columns)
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
            }

            return new ModelFace([.. positions], [.. positions.Select(position => Vector3.Normalize(position - center))], [.. coordinates], [.. indices]);
        }

        private static object? Describe(LlsdXml.Value value)
        {
            return value switch
            {
                LlsdXml.Map map => map.Entries.ToDictionary(static entry => entry.Key, static entry => Describe(entry.Value)),
                LlsdXml.Array array => array.Items.Select(Describe).ToArray(),
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<bool> flag => flag.Data,
                _ => value.ToString(),
            };
        }
    }
}
