using LibFopSLop.Client;
using LibFopSLop.Jpeg2000;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One file a bulk upload will send.</summary>
    public sealed record BulkUploadEntry(
        string Path,
        AssetUploadKind Kind,
        string AssetName,
        int SourceWidth,
        int SourceHeight,
        int TargetWidth,
        int TargetHeight,
        int Cost)
    {
        /// <summary>A texture at or above MIN_2K_TEXTURE_AREA (llagentbenefits.h:39).</summary>
        public bool Large => Kind == AssetUploadKind.Texture && (long)TargetWidth * TargetHeight >= BulkUploadPlanner.Min2KTextureArea;

        /// <summary>The texture is scaled to fit the maximum dimension (the ImageUploadResized case).</summary>
        public bool Downscaled => Kind == AssetUploadKind.Texture && (SourceWidth > TargetWidth || SourceHeight > TargetHeight);
    }

    /// <summary>The checked list and its total, the input of the bulk upload confirmation (LLFloaterBulkUpload).</summary>
    public sealed record BulkUploadPlan(IReadOnlyList<BulkUploadEntry> Entries, int FileCount, int TotalCost, int BvhCount, int LargeTextureCount)
    {
        public int SkippedCount => FileCount - Entries.Count;

        /// <summary>
        /// upload_bulk's notification (llviewermenufile.cpp:838-883): BVH-only leftovers get
        /// DoNotSupportBulkAnimationUpload, other leftovers BulkUploadIncompatibleFiles, nothing usable
        /// BulkUploadNoCompatibleFiles.
        /// </summary>
        public string? Notice
        {
            get
            {
                if (Entries.Count > 0)
                {
                    if (FileCount > Entries.Count)
                    {
                        return BvhCount == FileCount - Entries.Count ? BulkUploadPlanner.BvhNotice : BulkUploadPlanner.IncompatibleNotice;
                    }

                    return null;
                }

                return BvhCount == FileCount && FileCount > 0 ? BulkUploadPlanner.BvhNotice : BulkUploadPlanner.NoCompatibleNotice;
            }
        }
    }

    /// <summary>
    /// File > Upload > Multiple files… / Folder… (LLFileUploadBulk, LLFileUploadBulkFolder; upload_bulk,
    /// get_bulk_upload_expected_cost and do_bulk_upload in llviewermenufile.cpp:540-909). Divergences: sounds are
    /// sent as Ogg Vorbis files because the viewer has no WAV encoder, textures are encoded losslessly (the official
    /// encoder is lossy unless LosslessJ2CUpload), and glTF materials are not bulk-uploaded.
    /// </summary>
    public static class BulkUploadPlanner
    {
        public const string BvhNotice = "This viewer does not currently support bulk upload of BVH format animation files.";
        public const string IncompatibleNotice = "Some of the selected files can not be bulk-uploaded.";
        public const string NoCompatibleNotice = "Selected files can not be bulk-uploaded.";

        /// <summary>LLAgentBenefits::MIN_2K_TEXTURE_AREA.</summary>
        public const long Min2KTextureArea = 1024L * 1024L + 1;

        /// <summary>max_texture_dimension_X/Y (settings.xml default 2048) and LLViewerFetchedTexture::MAX_IMAGE_SIZE_DEFAULT.</summary>
        public const int MaximumTextureDimension = 2048;

        private const int SmallMaximumTextureDimension = 1024;
        private const int MinimumImageSize = 4;
        private const int MaximumImageSize = 4096;

        /// <summary>The asset kind for a file's extension, or null when bulk upload does not take it.</summary>
        public static AssetUploadKind? Classify(string path)
        {
            var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (LocalImageDecoder.Extensions.Contains(extension))
            {
                return AssetUploadKind.Texture;
            }

            return extension switch
            {
                ".ogg" => AssetUploadKind.Sound,
                ".anim" => AssetUploadKind.Animation,
                _ => null,
            };
        }

        /// <summary>
        /// get_bulk_upload_expected_cost: each usable file's cost, the BVH count and the large-texture count. A texture
        /// whose dimensions cannot be read is left out, like an image the official loader cannot open.
        /// </summary>
        public static BulkUploadPlan Plan(
            IReadOnlyList<string> paths,
            ViewerBenefits? benefits,
            bool allow2k,
            Func<string, (int Width, int Height)?> readTextureDimensions)
        {
            ArgumentNullException.ThrowIfNull(paths);
            ArgumentNullException.ThrowIfNull(readTextureDimensions);
            var entries = new List<BulkUploadEntry>(paths.Count);
            var total = 0;
            var bvh = 0;
            var large = 0;
            foreach (var path in paths)
            {
                if (string.Equals(System.IO.Path.GetExtension(path), ".bvh", StringComparison.OrdinalIgnoreCase))
                {
                    bvh++;
                    continue;
                }

                if (Classify(path) is not { } kind)
                {
                    continue;
                }

                var name = SanitizeAssetName(System.IO.Path.GetFileNameWithoutExtension(path));
                BulkUploadEntry entry;
                if (kind == AssetUploadKind.Texture)
                {
                    if (readTextureDimensions(path) is not { } size || size.Width <= 0 || size.Height <= 0)
                    {
                        continue;
                    }

                    var target = TargetTextureSize(size.Width, size.Height, allow2k);
                    entry = new BulkUploadEntry(path, kind, name, size.Width, size.Height, target.Width, target.Height, TextureCost(target.Width, target.Height, benefits));
                    if (entry.Large)
                    {
                        large++;
                    }
                }
                else
                {
                    var cost = kind == AssetUploadKind.Sound ? benefits?.SoundUploadCost : benefits?.AnimationUploadCost;
                    entry = new BulkUploadEntry(path, kind, name, 0, 0, 0, 0, cost ?? 0);
                }

                total += entry.Cost;
                entries.Add(entry);
            }

            return new BulkUploadPlan(entries, paths.Count, total, bvh, large);
        }

        /// <summary>
        /// do_bulk_upload's texture size: an image over the limit (2048, or 1024 when 2K is not allowed) is scaled to fit
        /// and contracted to a power of two; otherwise biasedScaleToPowerOfTwo(MAX_IMAGE_SIZE_DEFAULT) picks the size.
        /// </summary>
        public static (int Width, int Height) TargetTextureSize(int width, int height, bool allow2k)
        {
            var maximum = allow2k ? MaximumTextureDimension : SmallMaximumTextureDimension;
            if (width > maximum || height > maximum)
            {
                var scale = MathF.Min(maximum / (float)width, maximum / (float)height);
                return (
                    ContractDimToPowerOfTwo(Math.Clamp((int)MathF.Round(width * scale), MinimumImageSize, maximum)),
                    ContractDimToPowerOfTwo(Math.Clamp((int)MathF.Round(height * scale), MinimumImageSize, maximum)));
            }

            return (
                LocalImageDecoder.BiasedDimToPowerOfTwo(width, MaximumTextureDimension),
                LocalImageDecoder.BiasedDimToPowerOfTwo(height, MaximumTextureDimension));
        }

        /// <summary>LLImageRaw::contractDimToPowerOfTwo: the largest power of two not above the size (at least 4).</summary>
        public static int ContractDimToPowerOfTwo(int dimension, int minimum = MinimumImageSize)
        {
            var result = MaximumImageSize;
            while (result > dimension && result > minimum)
            {
                result >>= 1;
            }

            return result;
        }

        /// <summary>LLAgentBenefits::getTextureUploadCost(w, h): the first large price at or above the 2K area.</summary>
        public static int TextureCost(int width, int height, ViewerBenefits? benefits)
        {
            var baseCost = benefits?.TextureUploadCost ?? 0;
            if ((long)width * height >= Min2KTextureArea && benefits is { LargeTextureUploadCosts.Count: > 0 })
            {
                return benefits.LargeTextureUploadCosts[0];
            }

            return baseCost;
        }

        /// <summary>
        /// do_bulk_upload's asset name: the file name without its extension, non-ASCII and '|' replaced with '?',
        /// non-printable characters dropped and the ends trimmed.
        /// </summary>
        public static string SanitizeAssetName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            var buffer = new char[name.Length];
            var count = 0;
            foreach (var character in name)
            {
                if (character > 0x7F || character == '|')
                {
                    buffer[count++] = '?';
                }
                else if (character >= 0x20 && character != 0x7F)
                {
                    buffer[count++] = character;
                }
            }

            return new string(buffer, 0, count).Trim();
        }

        /// <summary>
        /// Decodes an image file, scales it to the planned size and encodes the texture codestream (3 components, or 4
        /// when any pixel is not opaque). Runs off the UI thread.
        /// </summary>
        public static byte[] PrepareTexture(byte[] fileBytes, int targetWidth, int targetHeight)
        {
            ArgumentNullException.ThrowIfNull(fileBytes);
            var decoded = LocalImageDecoder.DecodeOriginal(fileBytes)
                ?? throw new InvalidOperationException("The file is not an image this viewer can read.");
            var rgba = decoded.Width == targetWidth && decoded.Height == targetHeight
                ? decoded.Rgba
                : LocalImageDecoder.Scale(decoded.Rgba, decoded.Width, decoded.Height, targetWidth, targetHeight);
            if (LocalImageDecoder.HasAlpha(rgba))
            {
                return Jpeg2000Encoder.EncodeLossless(rgba, targetWidth, targetHeight, 4);
            }

            var rgb = new byte[targetWidth * targetHeight * 3];
            for (int source = 0, target = 0; target < rgb.Length; source += 4, target += 3)
            {
                rgb[target] = rgba[source];
                rgb[target + 1] = rgba[source + 1];
                rgb[target + 2] = rgba[source + 2];
            }

            return Jpeg2000Encoder.EncodeLossless(rgb, targetWidth, targetHeight, 3);
        }

        /// <summary>Reads an image file's dimensions from its header (null when unreadable).</summary>
        public static (int Width, int Height)? ReadTextureDimensions(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                return LocalImageDecoder.TryReadDimensions(bytes, out var width, out var height) ? (width, height) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>collect_files_recursive (llviewermenufile.cpp:1495-1509): every regular file below a folder.</summary>
        public static IReadOnlyList<string> CollectFilesRecursive(string directory)
        {
            var files = new List<string>();
            try
            {
                files.AddRange(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }
    }
}
