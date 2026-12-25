using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One prim's worth of a model file, written as the grid would store it. Size is in metres.</summary>
    public sealed record LocalModelPart(string Name, byte[] Asset, Vector3 Size, bool IsRigged, int Triangles, int Faces)
    {
        public override string ToString() => Name;
    }

    /// <summary>A model file read for a look at it in the world, without uploading.</summary>
    public sealed record LocalModel(string Path, DateTime LastWriteUtc, IReadOnlyList<LocalModelPart> Parts, IReadOnlyList<string> Notes)
    {
        /// <summary>The first part's name when a file of several unrigged shapes is put together.</summary>
        public const string Together = "All parts together";

        // Every level is the full shape; how the simpler levels look is for the upload window to show
        private static readonly ModelBuildOptions s_options = new() { MediumShare = 1, LowShare = 1, LowestShare = 1 };

        /// <exception cref="ModelImportException">The file cannot be read; the message is for the user.</exception>
        public static LocalModel Read(string path, CancellationToken token = default)
        {
            // Before reading: a file saved meanwhile is read again
            var written = File.GetLastWriteTimeUtc(path);
            var source = ModelImporter.Load(path);
            return Build(path, written, source, token);
        }

        internal static LocalModel Build(string path, DateTime written, ImportedModel source, CancellationToken token = default)
        {
            var built = ModelBuilder.Build(source, s_options, token);
            var parts = new List<LocalModelPart>();
            var notes = new List<string>(source.Notes);
            if (built.Instances.Count > 1 && source.Meshes.All(static mesh => mesh.Skin is null))
            {
                try
                {
                    var (joined, sharesFaces) = ModelBuilder.Join(source, Together);
                    var whole = ModelBuilder.Build(joined, s_options, token);
                    parts.Add(Part(whole, whole.Instances[0]) with { Name = Together });
                    if (sharesFaces)
                    {
                        notes.Add($"An object has {ModelGeometry.MaximumFaces} faces at most; the other materials share the last one.");
                    }
                }
                catch (ModelImportException exception)
                {
                    // Each part by itself can still be tried
                    notes.Add(exception.Message);
                }
            }

            parts.AddRange(built.Instances.Select(instance => Part(built, instance)));
            return new LocalModel(path, written, parts, [.. notes, .. built.Notes]);
        }

        private static LocalModelPart Part(BuiltModel built, ModelInstance instance)
        {
            var mesh = built.Meshes[instance.Mesh];
            return new LocalModelPart(string.IsNullOrWhiteSpace(instance.Name) ? mesh.Name : instance.Name, MeshAssetWriter.Write(mesh), instance.Scale,
                mesh.Skin is not null, mesh.High.TriangleCount, mesh.High.Faces.Count);
        }
    }

    /// <summary>
    /// The meshes of <see cref="LocalModel"/>s under ids of their own, so that the renderer loads them like the grid's.
    /// Lookups come from the decode threads.
    /// </summary>
    public sealed class LocalMeshRegistry
    {
        private readonly ConcurrentDictionary<Guid, byte[]> _assets = new();

        public static LocalMeshRegistry Shared { get; } = new();

        public int Count => _assets.Count;

        public Guid Add(byte[] asset)
        {
            var id = Guid.NewGuid();
            _assets[id] = asset;
            return id;
        }

        public void Remove(Guid id) => _assets.TryRemove(id, out _);

        public byte[]? Find(Guid id) => _assets.IsEmpty == false && _assets.TryGetValue(id, out var asset) ? asset : null;
    }
}
