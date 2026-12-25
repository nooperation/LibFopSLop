using System.Security.Cryptography;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Services;

/// <summary>Gives a built model the textures of the file it came from.</summary>
public static class ModelTexturePreparation
{
    /// <summary>
    /// Encodes the images the model's materials use and points its faces at them. An image used by several materials is
    /// sent once. Images the viewer cannot read are left out and named in <c>Notes</c>.
    /// </summary>
    public static (IReadOnlyList<ModelInstance> Instances, IReadOnlyList<ModelTexture> Textures, IReadOnlyList<string> Notes) Prepare(
        ImportedModel source, BuiltModel model, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(model);
        var textures = new List<ModelTexture>();
        var notes = new List<string>();
        var byImage = new Dictionary<string, int?>(StringComparer.Ordinal);
        var byMaterial = new Dictionary<int, int?>();
        foreach (var material in model.Materials.SelectMany(static faces => faces).Distinct().Order())
        {
            token.ThrowIfCancellationRequested();
            if (source.Materials[material].Image is not { } image)
            {
                continue;
            }

            // By content: a file read for two materials arrives as two arrays.
            var content = Convert.ToHexString(SHA256.HashData(image));
            if (byImage.TryGetValue(content, out var known) == false)
            {
                var name = source.Materials[material].ImageName ?? source.Materials[material].Name;
                known = null;
                if (LocalImageDecoder.TryReadDimensions(image, out var width, out var height))
                {
                    try
                    {
                        // A model's textures are at most 1024 on a side, as LLModelPreview scales them.
                        var (targetWidth, targetHeight) = BulkUploadPlanner.TargetTextureSize(width, height, allow2k: false);
                        var encoded = BulkUploadPlanner.PrepareTexture(image, targetWidth, targetHeight);
                        known = textures.Count;
                        textures.Add(new ModelTexture(BulkUploadPlanner.SanitizeAssetName(Path.GetFileNameWithoutExtension(name)), encoded, targetWidth, targetHeight));
                    }
                    catch (InvalidOperationException)
                    {
                        // Said below, like an image whose header is not known.
                    }
                }

                if (known is null)
                {
                    notes.Add($"The texture {name} could not be read and is left out.");
                }

                byImage[content] = known;
            }

            byMaterial[material] = known;
        }

        var instances = model.Instances.Select(instance => instance with
        {
            Faces = [.. instance.Faces.Select((face, index) => face with { Texture = byMaterial.GetValueOrDefault(model.Materials[instance.Mesh][index]) })],
        }).ToArray();
        return (instances, textures, notes);
    }
}
