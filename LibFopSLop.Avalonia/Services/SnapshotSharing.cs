using System.Text.RegularExpressions;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Where a picture was taken, without and with the parcel; both are empty when the resident may not know it.</summary>
    public sealed record SnapshotPlace(string Region, string Text, double GlobalX, double GlobalY, double GlobalZ);

    /// <summary>What a snapshot needs to become a texture in the inventory or an email (llpanelsnapshotinventory.cpp, llpanelsnapshotpostcard.cpp).</summary>
    public static partial class SnapshotSharing
    {
        /// <summary>DB_INV_ITEM_NAME_STR_LEN and DB_INV_ITEM_DESC_STR_LEN.</summary>
        public const int LongestName = 63;
        public const int LongestDescription = 127;

        public const int LongestMessage = 700;
        public const string DefaultSubject = "Postcard from Second Life.";
        public const string DefaultMessage = "Check this out!";

        /// <summary>The sizes of panel_snapshot_inventory.xml; 0 is the size nearest to the picture.</summary>
        public static IReadOnlyList<(string Label, int Width, int Height)> TextureSizes { get; } =
        [
            ("Like the picture", 0, 0),
            ("Small", 128, 128),
            ("Medium", 256, 256),
            ("Large", 512, 512),
            ("Wide", 1024, 512),
            ("Huge", 1024, 1024),
            ("Full wide", 2048, 1024),
            ("Full", 2048, 2048),
        ];

        public static (int Width, int Height) TextureSize(int choice, int pictureWidth, int pictureHeight)
        {
            var size = TextureSizes[Math.Clamp(choice, 0, TextureSizes.Count - 1)];
            return size.Width == 0 ? BulkUploadPlanner.TargetTextureSize(pictureWidth, pictureHeight, allow2k: false) : (size.Width, size.Height);
        }

        /// <summary>The largest middle part of a picture that has the shape of the target.</summary>
        internal static (int X, int Y, int Width, int Height) MiddlePart(int width, int height, int targetWidth, int targetHeight)
        {
            var wanted = (double)targetWidth / targetHeight;
            var partWidth = Math.Clamp((int)Math.Round(height * wanted), 1, width);
            var partHeight = Math.Clamp((int)Math.Round(width / wanted), 1, height);
            return ((width - partWidth) / 2, (height - partHeight) / 2, partWidth, partHeight);
        }

        /// <summary>The picture as a texture: squeezed to the size, as in the official viewer, or cut to its shape.</summary>
        internal static byte[] ToTexture(WorldViewportCapture capture, int width, int height, bool cut)
        {
            var pixels = SnapshotEncoder.ToTopDown(capture);
            var part = cut ? MiddlePart(capture.Width, capture.Height, width, height) : (X: 0, Y: 0, capture.Width, capture.Height);
            if (part.Width != capture.Width || part.Height != capture.Height)
            {
                var kept = new byte[part.Width * part.Height * 4];
                for (var row = 0; row < part.Height; row++)
                {
                    pixels.AsSpan((((part.Y + row) * capture.Width) + part.X) * 4, part.Width * 4).CopyTo(kept.AsSpan(row * part.Width * 4));
                }

                pixels = kept;
            }

            var scaled = part.Width == width && part.Height == height ? pixels : LocalImageDecoder.Scale(pixels, part.Width, part.Height, width, height);
            return BulkUploadPlanner.EncodeTexture(scaled, width, height, withAlpha: false);
        }

        /// <summary>LLSnapshotLivePreview::saveTexture (llsnapshotlivepreview.cpp:1056-1062); the parcel would often leave no room for the region.</summary>
        public static string TextureName(SnapshotPlace place) => Cut(place.Text.Length == 0 ? "Snapshot" : "Snapshot : " + place.Region, LongestName);

        public static string TextureDescription(SnapshotPlace place, string taker) =>
            Cut(place.Text.Length == 0 ? $"Taken by {taker}" : $"Taken by {taker} at {place.Text}", LongestDescription);

        private static string Cut(string text, int longest) => text.Length <= longest ? text : text[..longest].TrimEnd();

        /// <summary>One address or several with commas between them (LLPanelSnapshotPostcard::onSend).</summary>
        public static bool AreRecipients(string? text) => text is not null && Recipients().IsMatch(text.Trim());

        [GeneratedRegex(@"^[A-Za-z0-9._%+\-']+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}(\s*,\s*[A-Za-z0-9._%+\-']+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,})*$")]
        private static partial Regex Recipients();
    }
}
