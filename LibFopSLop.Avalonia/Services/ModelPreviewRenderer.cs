using System.Numerics;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Draws a model for the upload window on the processor: flat shaded triangles with their pictures and a depth buffer. The window redraws
/// only when something changes, so this needs no graphics context of its own.
/// </summary>
public static class ModelPreviewRenderer
{
    /// <summary>The levels in the order of <see cref="BuiltModel.Triangles"/>, then the physics shape.</summary>
    public const int PhysicsView = 4;

    /// <summary>A triangle in the model's own space with its colour, and where its corners lie on its picture if it has one.</summary>
    public readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Color)
    {
        public ModelPreviewTexture? Texture { get; init; }
        public Vector2 PictureA { get; init; }
        public Vector2 PictureB { get; init; }
        public Vector2 PictureC { get; init; }
    }

    public static IReadOnlyList<Triangle> Triangles(BuiltModel model, int view, IReadOnlyDictionary<int, ModelPreviewTexture>? textures = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = new List<Triangle>();
        foreach (var instance in model.Instances)
        {
            var mesh = model.Meshes[instance.Mesh];
            var placement = Matrix4x4.CreateScale(instance.Scale) * Matrix4x4.CreateFromQuaternion(instance.Rotation) * Matrix4x4.CreateTranslation(instance.Position);
            if (view == PhysicsView)
            {
                AddPhysics(result, mesh.Physics, placement);
                continue;
            }

            var level = view switch { 0 => mesh.High, 1 => mesh.Medium, 2 => mesh.Low, _ => mesh.Lowest };
            for (var index = 0; index < level.Faces.Count; index++)
            {
                var color = index < instance.Faces.Count ? instance.Faces[index].Color : Vector4.One;
                var texture = textures?.GetValueOrDefault(model.Materials[instance.Mesh][index]);
                AddFace(result, level.Faces[index], placement, new Vector3(color.X, color.Y, color.Z), texture);
            }
        }

        return result;
    }

    /// <summary>Draws into a BGRA buffer. <paramref name="size"/> is the model's extent, which decides how far away the eye is.</summary>
    public static byte[] Draw(IReadOnlyList<Triangle> triangles, Vector3 size, float yaw, float pitch, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        var pixels = new byte[width * height * 4];
        var depth = new float[width * height];
        for (var pixel = 0; pixel < depth.Length; pixel++)
        {
            pixels[pixel * 4] = 58;
            pixels[(pixel * 4) + 1] = 50;
            pixels[(pixel * 4) + 2] = 46;
            pixels[(pixel * 4) + 3] = 255;
        }

        var reach = Math.Max(size.Length() * 0.5f, 1e-4f);
        var scale = Math.Min(width, height) * 0.48f / reach;
        // Turn about up, then tip toward the eye, which looks along +y.
        var turn = Matrix4x4.CreateRotationZ(yaw) * Matrix4x4.CreateRotationX(pitch);
        var light = Vector3.Normalize(new Vector3(-0.4f, -1f, 0.7f));
        foreach (var triangle in triangles)
        {
            Vector3 a = Vector3.Transform(triangle.A, turn), b = Vector3.Transform(triangle.B, turn), c = Vector3.Transform(triangle.C, turn);
            var normal = Vector3.Cross(b - a, c - a);
            var length = normal.Length();
            if (length <= 0 || float.IsFinite(length) == false)
            {
                continue;
            }

            normal /= length;
            // Surfaces are drawn from both sides; the back is darker, which shows a model that is inside out.
            var facing = normal.Y < 0;
            var shade = facing ? 0.3f + (0.7f * Math.Max(0, Vector3.Dot(normal, light))) : 0.18f;
            Fill(Project(a), Project(b), Project(c), triangle.Color * shade, triangle);
        }

        return pixels;

        Vector3 Project(Vector3 point)
        {
            // Nearer is larger, so that an empty depth buffer of zeroes is behind everything.
            return new Vector3((width * 0.5f) + (point.X * scale), (height * 0.5f) - (point.Z * scale), (reach * 2) - point.Y);
        }

        void Fill(Vector3 a, Vector3 b, Vector3 c, Vector3 color, in Triangle triangle)
        {
            var area = ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
            if (Math.Abs(area) < 1e-6f)
            {
                return;
            }

            var left = Math.Max(0, (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
            var right = Math.Min(width - 1, (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
            var top = Math.Max(0, (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            var bottom = Math.Min(height - 1, (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            byte red = Channel(color.X), green = Channel(color.Y), blue = Channel(color.Z);
            for (var y = top; y <= bottom; y++)
            {
                for (var x = left; x <= right; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    var wa = (((b.X - px) * (c.Y - py)) - ((b.Y - py) * (c.X - px))) / area;
                    var wb = (((c.X - px) * (a.Y - py)) - ((c.Y - py) * (a.X - px))) / area;
                    var wc = 1 - wa - wb;
                    if (wa < 0 || wb < 0 || wc < 0)
                    {
                        continue;
                    }

                    var pixel = (y * width) + x;
                    var near = (wa * a.Z) + (wb * b.Z) + (wc * c.Z);
                    if (near <= depth[pixel])
                    {
                        continue;
                    }

                    if (triangle.Texture is { } texture)
                    {
                        var place = (triangle.PictureA * wa) + (triangle.PictureB * wb) + (triangle.PictureC * wc);
                        var texel = Texel(texture, place);
                        if (texture.Rgba[texel + 3] < 128)
                        {
                            // See-through parts show what is behind them; half see-through ones count as solid.
                            continue;
                        }

                        red = Channel(color.X * texture.Rgba[texel] / 255f);
                        green = Channel(color.Y * texture.Rgba[texel + 1] / 255f);
                        blue = Channel(color.Z * texture.Rgba[texel + 2] / 255f);
                    }

                    depth[pixel] = near;
                    pixels[pixel * 4] = blue;
                    pixels[(pixel * 4) + 1] = green;
                    pixels[(pixel * 4) + 2] = red;
                }
            }
        }

        static int Texel(ModelPreviewTexture texture, Vector2 place)
        {
            // Pictures repeat, and their rows run down while the coordinate runs up.
            var column = Math.Min((int)((place.X - MathF.Floor(place.X)) * texture.Width), texture.Width - 1);
            var up = place.Y - MathF.Floor(place.Y);
            var row = Math.Min((int)((1 - up) * texture.Height), texture.Height - 1);
            return ((row * texture.Width) + column) * 4;
        }

        static byte Channel(float value)
        {
            return (byte)(Math.Clamp(value, 0, 1) * 255);
        }
    }

    private static void AddPhysics(List<Triangle> result, ModelPhysics physics, Matrix4x4 placement)
    {
        var color = new Vector3(0.45f, 0.7f, 1f);
        if (physics.Triangles is { } triangles)
        {
            foreach (var face in triangles.Faces)
            {
                AddFace(result, face, placement, color);
            }

            return;
        }

        IReadOnlyList<IReadOnlyList<Vector3>> hulls = physics.Hulls.Count > 0 ? physics.Hulls : [physics.BaseHull];
        for (var index = 0; index < hulls.Count; index++)
        {
            // Neighbouring hulls differ in shade, or several would look like one.
            var shade = 0.7f + (0.3f * (index % 3) / 2f);
            var corners = new List<Vector3>();
            if (ConvexHull3D.Build([.. hulls[index]], corners) == false)
            {
                continue;
            }

            for (var corner = 0; corner + 2 < corners.Count; corner += 3)
            {
                result.Add(new Triangle(
                    Vector3.Transform(corners[corner], placement),
                    Vector3.Transform(corners[corner + 1], placement),
                    Vector3.Transform(corners[corner + 2], placement),
                    color * shade));
            }
        }
    }

    private static void AddFace(List<Triangle> result, ModelFace face, Matrix4x4 placement, Vector3 color, ModelPreviewTexture? texture = null)
    {
        for (var corner = 0; corner + 2 < face.Indices.Length; corner += 3)
        {
            result.Add(new Triangle(
                Vector3.Transform(face.Positions[face.Indices[corner]], placement),
                Vector3.Transform(face.Positions[face.Indices[corner + 1]], placement),
                Vector3.Transform(face.Positions[face.Indices[corner + 2]], placement),
                color)
            {
                Texture = texture,
                PictureA = face.TextureCoordinates[face.Indices[corner]],
                PictureB = face.TextureCoordinates[face.Indices[corner + 1]],
                PictureC = face.TextureCoordinates[face.Indices[corner + 2]],
            });
        }
    }
}
