using System.Globalization;
using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// 360° snapshots (llfloater360capture.cpp): six square pictures around the camera become one equirectangular image, the
    /// form that picture viewers and web sites turn into a view one can look around in.
    /// </summary>
    public static class PanoramaComposer
    {
        private const string XmpHeader = "http://ns.adobe.com/xap/1.0/\0";

        /// <summary>One side of the cube: where it looks and what is up in its picture, in region space.</summary>
        public readonly record struct Side(Vector3 Look, Vector3 Up)
        {
            public Vector3 Right => Vector3.Cross(Look, Up);
        }

        /// <summary>
        /// The six sides for a camera that faces <paramref name="heading"/> (radians, from east over north): ahead, right, behind,
        /// left, up and down. Ahead is the middle of the image.
        /// </summary>
        public static Side[] Sides(float heading)
        {
            var ahead = new Vector3(MathF.Cos(heading), MathF.Sin(heading), 0);
            var up = Vector3.UnitZ;
            var right = Vector3.Cross(ahead, up);
            return [new(ahead, up), new(right, up), new(-ahead, up), new(-right, up), new(up, -ahead), new(-up, ahead)];
        }

        /// <summary>Wide enough that the outermost pixel centres of two sides meet on their common edge.</summary>
        public static float FieldOfView(int sidePixels) => 2 * MathF.Atan(sidePixels / (float)(sidePixels - 1));

        /// <summary>Enough for the middle of a side, where the image shows it largest.</summary>
        public static int SidePixels(int imageWidth) => imageWidth * 3 / 8;

        /// <summary>Compass direction of the middle of the image: 0 north, 90 east.</summary>
        public static double CompassDegrees(float heading) => Math.Round(450 - (heading * 180 / Math.PI), 1) % 360;

        /// <summary>Puts the pictures of <see cref="Sides"/> together. All pixels are RGBA, bottom row first.</summary>
        public static WorldViewportCapture Compose(IReadOnlyList<WorldViewportCapture> pictures, int width)
        {
            var height = width / 2;
            var output = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
            // Ahead is +X here, whatever the camera's direction was
            var sides = Sides(0);
            Parallel.For(0, height, row =>
            {
                var (sinLatitude, cosLatitude) = Math.SinCos((((row + 0.5) / height) - 0.5) * Math.PI);
                for (var column = 0; column < width; column++)
                {
                    var (sinTurn, cosTurn) = Math.SinCos((((column + 0.5) / width) - 0.5) * 2 * Math.PI);
                    var direction = new Vector3((float)(cosLatitude * cosTurn), (float)(-cosLatitude * sinTurn), (float)sinLatitude);
                    var index = FindSide(direction);
                    var side = sides[index];
                    var depth = Vector3.Dot(direction, side.Look);
                    Sample(
                        pictures[index],
                        Vector3.Dot(direction, side.Right) / depth,
                        Vector3.Dot(direction, side.Up) / depth,
                        output.AsSpan(((row * width) + column) * 4, 4));
                }
            });
            return new WorldViewportCapture(width, height, output) { Frame = pictures[0].Frame };
        }

        /// <summary>Marks a JPEG as a full 360° picture (Google's GPano properties, as the official viewer writes them).</summary>
        public static byte[] AddMetadata(byte[] jpeg, int width, int height, double compassDegrees)
        {
            var xmp = string.Create(CultureInfo.InvariantCulture, $"""
                <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" xmlns:GPano="http://ns.google.com/photos/1.0/panorama/" GPano:UsePanoramaViewer="True" GPano:ProjectionType="equirectangular" GPano:PoseHeadingDegrees="{compassDegrees:0.0}" GPano:CroppedAreaImageWidthPixels="{width}" GPano:CroppedAreaImageHeightPixels="{height}" GPano:FullPanoWidthPixels="{width}" GPano:FullPanoHeightPixels="{height}" GPano:CroppedAreaLeftPixels="0" GPano:CroppedAreaTopPixels="0"/></rdf:RDF></x:xmpmeta><?xpacket end="r"?>
                """);
            var payload = Encoding.UTF8.GetBytes(XmpHeader + xmp);
            var length = payload.Length + 2;
            // Right behind the start-of-image marker
            return [.. jpeg.AsSpan(0, 2), 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. payload, .. jpeg.AsSpan(2)];
        }

        private static int FindSide(Vector3 direction)
        {
            var size = Vector3.Abs(direction);
            if (size.Z >= size.X && size.Z >= size.Y)
            {
                return direction.Z > 0 ? 4 : 5;
            }

            if (size.X >= size.Y)
            {
                return direction.X > 0 ? 0 : 2;
            }

            return direction.Y < 0 ? 1 : 3;
        }

        // x and y run from -1 to 1 between the centres of the outermost pixels
        private static void Sample(WorldViewportCapture picture, float x, float y, Span<byte> target)
        {
            var last = picture.Width - 1;
            var column = Math.Clamp((x + 1) / 2 * last, 0, last);
            var row = Math.Clamp((y + 1) / 2 * last, 0, last);
            var left = Math.Min((int)column, last - 1);
            var bottom = Math.Min((int)row, last - 1);
            var toRight = column - left;
            var toTop = row - bottom;
            var pixels = picture.RgbaPixelsBottomUp;
            var offset = ((bottom * picture.Width) + left) * 4;
            var above = offset + (picture.Width * 4);
            for (var channel = 0; channel < 3; channel++)
            {
                var low = pixels[offset + channel] + ((pixels[offset + 4 + channel] - pixels[offset + channel]) * toRight);
                var high = pixels[above + channel] + ((pixels[above + 4 + channel] - pixels[above + channel]) * toRight);
                target[channel] = (byte)(low + ((high - low) * toTop) + 0.5f);
            }

            target[3] = 255;
        }
    }
}
