using System.Numerics;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client.Models
{
    /// <summary>A texture of a model, encoded as JPEG 2000. The size is what the price is worked out from.</summary>
    public sealed record ModelTexture(string Name, ReadOnlyMemory<byte> Jpeg2000, int Width, int Height);

    /// <summary>How one face of an uploaded object looks. <paramref name="Texture"/> is an index into the upload's textures.</summary>
    public sealed record ModelFaceLook(Vector4 Color, bool FullBright = false, int? Texture = null);

    /// <summary>One prim of the uploaded object: a mesh, by index, and where it stands relative to the others.</summary>
    public sealed record ModelInstance(int Mesh, string Name, Vector3 Position, Quaternion Rotation, Vector3 Scale, IReadOnlyList<ModelFaceLook> Faces);

    /// <summary>A model to upload. The first instance becomes the root of the linkset.</summary>
    public sealed record ModelUpload(string Name, IReadOnlyList<ModelMesh> Meshes, IReadOnlyList<ModelInstance> Instances, IReadOnlyList<ModelTexture> Textures)
    {
        public Guid? FolderId { get; init; }
        public Guid? TextureFolderId { get; init; }
        public AssetUploadPermissions Permissions { get; init; } = AssetUploadPermissions.Default;
    }

    /// <summary>
    /// The simulator's price and weights for a model (LLFloaterModelPreview::handleModelPhysicsFeeReceived).
    /// <paramref name="LandImpact"/> is before rounding; <paramref name="Data"/> holds everything it said.
    /// </summary>
    public sealed record ModelUploadQuote(ModelUpload Upload, int Price, double LandImpact, double DownloadWeight, double PhysicsWeight,
        double ServerWeight, LlsdXml.Map Data)
    {
        internal Uri? Uploader { get; init; }

        /// <summary>The written meshes, so that what is uploaded is exactly what was priced.</summary>
        internal IReadOnlyList<byte[]> MeshAssets { get; init; } = [];

        /// <summary>Bytes of mesh data the upload sends.</summary>
        public long MeshBytes => MeshAssets.Sum(static asset => (long)asset.Length);
    }

    /// <summary>A finished upload. The ids are empty when the simulator did not name them.</summary>
    public sealed record UploadedModel(Guid ItemId, Guid AssetId, int Price, LlsdXml.Map Data);

    /// <summary>The simulator refused a model. <see cref="Identifier"/> is its own code for the reason.</summary>
    public sealed class ModelUploadException : Exception
    {
        public ModelUploadException(string code, string? identifier = null, string? detail = null)
            : base(detail is null ? code : $"{code}: {detail}")
        {
            Code = code;
            Identifier = identifier;
            Detail = detail;
        }

        public string Code { get; }
        public string? Identifier { get; }
        public string? Detail { get; }
    }
}
