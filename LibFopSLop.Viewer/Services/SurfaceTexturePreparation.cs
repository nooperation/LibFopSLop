using System.Security.Cryptography;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services;

/// <summary>What a picture is for in a material.</summary>
public enum SurfaceMap
{
    BaseColor,
    MetallicRoughness,
    Emissive,
    Normal,
}

/// <summary>
/// One texture a material needs. Equal <paramref name="Key"/>s give equal textures, so they are uploaded once.
/// <paramref name="Occlusion"/> goes into the red of a metal and roughness picture; without either, red is full.
/// </summary>
public sealed record SurfaceTexture(
    SurfaceMap Map,
    string Name,
    string Key,
    ImportedPicture? Picture,
    ImportedPicture? Occlusion,
    bool KeepRed,
    int SourceWidth,
    int SourceHeight,
    int Width,
    int Height);

/// <summary>
/// Turns the pictures of a glTF material into the textures of a Second Life material (LLMaterialEditor::loadMaterial,
/// llmaterialeditor.cpp:2623, and LLTinyGLTFHelper::initFetchedTextures, lltinygltfhelper.cpp:73).
/// </summary>
public static class SurfaceTexturePreparation
{
    private const int LongestTextureName = 64;

    public static string Label(SurfaceMap map) => map switch
    {
        SurfaceMap.BaseColor => "Base Color",
        SurfaceMap.MetallicRoughness => "Metallic Roughness",
        SurfaceMap.Emissive => "Emissive",
        _ => "Normal",
    };

    /// <summary>The textures of a material, and what could not be read. Decodes nothing.</summary>
    public static (IReadOnlyList<SurfaceTexture> Textures, IReadOnlyList<string> Notes) Plan(ImportedSurface surface, bool allow2k)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var textures = new List<SurfaceTexture>();
        var notes = new List<string>();
        Add(SurfaceMap.BaseColor, surface.BaseColorPicture, null);
        Add(SurfaceMap.MetallicRoughness, surface.MetallicRoughnessPicture, surface.OcclusionPicture);
        Add(SurfaceMap.Emissive, surface.EmissivePicture, null);
        Add(SurfaceMap.Normal, surface.NormalPicture, null);
        return (textures, notes);

        void Add(SurfaceMap map, ImportedPicture? picture, ImportedPicture? occlusion)
        {
            var size = Size(picture);
            var shade = Size(occlusion);
            if (size is null)
            {
                picture = null;
            }

            if (shade is null)
            {
                occlusion = null;
            }

            if ((size ?? shade) is not { } source)
            {
                return;
            }

            var (width, height) = BulkUploadPlanner.TargetTextureSize(source.Width, source.Height, allow2k);
            var keepRed = map != SurfaceMap.MetallicRoughness || (surface.OcclusionIsPacked && picture is not null);
            var kind = map == SurfaceMap.BaseColor ? "color" : map == SurfaceMap.MetallicRoughness && keepRed == false ? "packed" : "plain";
            textures.Add(new SurfaceTexture(map, TextureName((picture ?? occlusion)!.Name, Label(map)), $"{kind} {width}x{height} {Hash(picture)} {Hash(occlusion)}",
                picture, occlusion, keepRed, source.Width, source.Height, width, height));
        }

        (int Width, int Height)? Size(ImportedPicture? picture)
        {
            if (picture is null)
            {
                return null;
            }

            if (LocalImageDecoder.TryReadDimensions(picture.Data, out var width, out var height) && width > 0 && height > 0)
            {
                return (width, height);
            }

            notes.Add(picture.Name.Length == 0 ? "A picture could not be read and is left out." : $"The picture {picture.Name} could not be read and is left out.");
            return null;
        }
    }

    /// <summary>The pixels as they will be uploaded.</summary>
    public static byte[] Render(SurfaceTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        var pixels = texture.Picture is { } picture ? Scaled(picture) : White();
        if (texture.KeepRed == false)
        {
            var shade = texture.Occlusion is { } occlusion ? Scaled(occlusion) : null;
            for (var index = 0; index < pixels.Length; index += 4)
            {
                pixels[index] = shade is null ? (byte)255 : shade[index];
            }
        }

        if (texture.Map != SurfaceMap.BaseColor)
        {
            // Only the base colour has alpha.
            for (var index = 3; index < pixels.Length; index += 4)
            {
                pixels[index] = 255;
            }
        }

        return pixels;

        byte[] Scaled(ImportedPicture source)
        {
            var decoded = LocalImageDecoder.DecodeOriginal(source.Data) ?? throw new InvalidOperationException($"The picture {source.Name} could not be read.");
            return decoded.Width == texture.Width && decoded.Height == texture.Height
                ? decoded.Rgba
                : LocalImageDecoder.Scale(decoded.Rgba, decoded.Width, decoded.Height, texture.Width, texture.Height);
        }

        byte[] White()
        {
            var white = new byte[texture.Width * texture.Height * 4];
            Array.Fill(white, (byte)255);
            return white;
        }
    }

    public static byte[] Encode(SurfaceTexture texture)
    {
        var pixels = Render(texture);
        return BulkUploadPlanner.EncodeTexture(pixels, texture.Width, texture.Height, LocalImageDecoder.HasAlpha(pixels), exact: texture.Map == SurfaceMap.Normal);
    }

    /// <summary>What is still to pay for a set of materials: a texture they share is paid for once.</summary>
    public static int Cost(IEnumerable<SurfaceTexture> textures, IReadOnlyCollection<string> uploaded, ViewerBenefits? benefits)
    {
        return textures.DistinctBy(static texture => texture.Key).Where(texture => uploaded.Contains(texture.Key) == false)
            .Sum(texture => BulkUploadPlanner.TextureCost(texture.Width, texture.Height, benefits));
    }

    /// <summary>getImageNameFromUri: the picture's name, with what it is for unless that is in the name already.</summary>
    public static string TextureName(string picture, string label)
    {
        ArgumentNullException.ThrowIfNull(picture);
        ArgumentNullException.ThrowIfNull(label);
        var name = Path.GetFileNameWithoutExtension(picture.Replace('\\', '/'));
        name = name.Length > LongestTextureName ? name[..(LongestTextureName - 1)] : name;
        if (name.Length == 0)
        {
            return label;
        }

        return Bare(name).Contains(Bare(label), StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({label})";

        static string Bare(string text) => string.Concat(text.Where(static letter => char.IsWhiteSpace(letter) == false));
    }

    private static string Hash(ImportedPicture? picture) => picture is null ? "-" : Convert.ToHexString(SHA256.HashData(picture.Data));
}
