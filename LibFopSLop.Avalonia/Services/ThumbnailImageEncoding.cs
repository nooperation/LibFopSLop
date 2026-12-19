using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What an existing texture needs before it can be an inventory thumbnail.</summary>
    public enum ThumbnailTextureFit
    {
        /// <summary>Square and 64-256 px: assign its id directly.</summary>
        Direct,

        /// <summary>Square but over 256 px: scale it down and upload a new thumbnail.</summary>
        Rescale,

        /// <summary>Not square, or under 64 px: refused (ThumbnailDimentionsLimit).</summary>
        Rejected,
    }

    /// <summary>
    /// Inventory thumbnail images (LLFloaterSimpleSnapshot::uploadThumbnail and LLFloaterChangeItemThumbnail).
    /// - Files under 64 px on either side are refused (LLViewerTextureList::createUploadFile, llviewertexturelist.cpp:1493).
    /// - Others are stretched to a square whose side is biasedDimToPowerOfTwo(longest side, 256)
    ///   (convertToUploadFile with force_square, :1540-1546). The square is encoded losslessly: at most 256² is small.
    /// - An existing texture is used as is when square and 64-256 px, re-uploaded scaled when square and larger, and
    ///   refused otherwise (assignAndValidateAsset, llfloaterchangeitemthumbnail.cpp:720-777).
    /// </summary>
    public static class ThumbnailImageEncoding
    {
        public const int MinimumDimension = 64;
        public const int MaximumDimension = 256;

        public static ThumbnailTextureFit ClassifyTexture(int width, int height)
        {
            if (width != height || width < MinimumDimension)
            {
                return ThumbnailTextureFit.Rejected;
            }

            return width > MaximumDimension ? ThumbnailTextureFit.Rescale : ThumbnailTextureFit.Direct;
        }

        /// <summary>The square side an image of this size uploads at.</summary>
        public static int SquareSide(int width, int height) =>
            LocalImageDecoder.BiasedDimToPowerOfTwo(Math.Max(width, height), MaximumDimension);

        /// <summary>Encodes an image file (PNG, JPEG, BMP, TGA or JPEG2000) as a thumbnail codestream.</summary>
        /// <exception cref="InvalidOperationException">The file is unreadable or too small.</exception>
        public static byte[] EncodeFile(byte[] fileBytes)
        {
            ArgumentNullException.ThrowIfNull(fileBytes);
            var decoded = LocalImageDecoder.DecodeOriginal(fileBytes)
                ?? throw new InvalidOperationException("The selected file is not an image this viewer can read.");
            return Encode(decoded.Rgba, decoded.Width, decoded.Height);
        }

        /// <summary>
        /// LLFloaterSimpleSnapshot: the snapshot is a colour-only layer (SNAPSHOT_TYPE_COLOR), so the bottom-up RGBA
        /// read-back is flipped to top-down rows with opaque alpha before encoding (three components).
        /// </summary>
        public static byte[] OpaqueTopDown(byte[] rgbaBottomUp, int width, int height)
        {
            ArgumentNullException.ThrowIfNull(rgbaBottomUp);
            var stride = width * 4;
            if (rgbaBottomUp.Length < stride * height)
            {
                throw new ArgumentException("The pixel buffer is smaller than width x height x 4.", nameof(rgbaBottomUp));
            }

            var result = new byte[stride * height];
            for (var row = 0; row < height; row++)
            {
                var source = rgbaBottomUp.AsSpan((height - 1 - row) * stride, stride);
                var target = result.AsSpan(row * stride, stride);
                source.CopyTo(target);
                for (var alpha = 3; alpha < stride; alpha += 4)
                {
                    target[alpha] = 255;
                }
            }

            return result;
        }

        /// <summary>Encodes RGBA pixels as a thumbnail codestream.</summary>
        /// <exception cref="InvalidOperationException">The image is under 64 px on a side.</exception>
        public static byte[] Encode(byte[] rgba, int width, int height)
        {
            ArgumentNullException.ThrowIfNull(rgba);
            if (width < MinimumDimension || height < MinimumDimension)
            {
                throw new InvalidOperationException($"Images below {MinimumDimension} x {MinimumDimension} pixels are not allowed. Actual size: {width} x {height}px");
            }

            var side = SquareSide(width, height);
            var square = width == side && height == side ? rgba : LocalImageDecoder.Scale(rgba, width, height, side, side);
            if (LocalImageDecoder.HasAlpha(square))
            {
                return Jpeg2000Encoder.EncodeLossless(square, side, side, 4);
            }

            var rgb = new byte[side * side * 3];
            for (int source = 0, target = 0; target < rgb.Length; source += 4, target += 3)
            {
                rgb[target] = square[source];
                rgb[target + 1] = square[source + 1];
                rgb[target + 2] = square[source + 2];
            }

            return Jpeg2000Encoder.EncodeLossless(rgb, side, side, 3);
        }
    }
}
