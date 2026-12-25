using System.Numerics;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client.Models
{
    /// <summary>A picture file as it was found in, or next to, the imported file.</summary>
    public sealed record ImportedPicture(string Name, byte[] Data);

    /// <summary>A glTF material with everything a Second Life material can hold. Colours are linear, as both store them.</summary>
    public sealed record ImportedSurface(string? Name)
    {
        public Vector4 BaseColor { get; init; } = Vector4.One;

        public float Metallic { get; init; } = 1;

        public float Roughness { get; init; } = 1;

        public Vector3 Emissive { get; init; }

        public PbrAlphaMode AlphaMode { get; init; }

        public float AlphaCutoff { get; init; } = PbrMaterialOverride.DefaultAlphaCutoff;

        public bool DoubleSided { get; init; }

        public ImportedPicture? BaseColorPicture { get; init; }

        public ImportedPicture? NormalPicture { get; init; }

        /// <summary>Roughness in green and metal in blue.</summary>
        public ImportedPicture? MetallicRoughnessPicture { get; init; }

        public ImportedPicture? EmissivePicture { get; init; }

        /// <summary>Occlusion (red) when it has a picture of its own.</summary>
        public ImportedPicture? OcclusionPicture { get; init; }

        /// <summary>The red of <see cref="MetallicRoughnessPicture"/> is the occlusion already.</summary>
        public bool OcclusionIsPacked { get; init; }
    }

    /// <summary>The materials of a glTF file.</summary>
    public sealed record ImportedSurfaces(string? SceneName, IReadOnlyList<ImportedSurface> Surfaces)
    {
        /// <summary>What was left out, in words for the user.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];

        private static readonly string[] s_extensions = [".glb", ".gltf"];

        /// <exception cref="ModelImportException">The file cannot be used; the message says why.</exception>
        public static ImportedSurfaces Load(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var full = Path.GetFullPath(path);
            if (s_extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase) == false)
            {
                throw new ModelImportException("Materials are read from .gltf and .glb files.");
            }

            var files = new ModelFiles(Path.GetDirectoryName(full)!);
            var found = ModelImporter.Guard(full, bytes => GltfModelReader.ReadSurfaces(bytes, files));
            if (found.Surfaces.Count == 0)
            {
                throw new ModelImportException("The file holds no materials.");
            }

            return files.Notes.Count == 0 ? found : found with { Notes = [.. found.Notes, .. files.Notes.Distinct()] };
        }
    }
}
