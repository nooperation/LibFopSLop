using System.Security.Cryptography;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Services;

/// <summary>A model file's picture for the preview: rows top down, four bytes (RGBA) a pixel.</summary>
public sealed record ModelPreviewTexture(int Width, int Height, byte[] Rgba)
{
    /// <summary>The preview is a few hundred pixels wide, so finer pictures would only flicker.</summary>
    private const int MaximumSide = 512;

    /// <summary>The readable pictures by index in <see cref="ImportedModel.Materials"/>. The price step names the unreadable ones.</summary>
    public static IReadOnlyDictionary<int, ModelPreviewTexture> Load(ImportedModel model, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = new Dictionary<int, ModelPreviewTexture>();
        var known = new Dictionary<string, ModelPreviewTexture?>(StringComparer.Ordinal);
        for (var index = 0; index < model.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (model.Materials[index].Image is not { } image)
            {
                continue;
            }

            var content = Convert.ToHexString(SHA256.HashData(image));
            if (known.TryGetValue(content, out var texture) == false)
            {
                texture = Read(image);
                known[content] = texture;
            }

            if (texture is not null)
            {
                result[index] = texture;
            }
        }

        return result;
    }

    private static ModelPreviewTexture? Read(byte[] image)
    {
        try
        {
            if (LocalImageDecoder.DecodeOriginal(image) is not { } decoded)
            {
                return null;
            }

            var (width, height, rgba) = decoded;
            var targetWidth = Math.Min(width, MaximumSide);
            var targetHeight = Math.Min(height, MaximumSide);
            return targetWidth == width && targetHeight == height
                ? new ModelPreviewTexture(width, height, rgba)
                : new ModelPreviewTexture(targetWidth, targetHeight, LocalImageDecoder.Scale(rgba, width, height, targetWidth, targetHeight));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Any file can be named as a picture; one that is not leaves its faces plain.
            return null;
        }
    }
}
