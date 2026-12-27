using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Sky bodies and the official star field. <c>LLVOWLSky::initStars</c> places 1000 stars once on
    /// the upper half of the 15000 m sky dome (x, y uniform in [-0.5, 0.5], z in [0, 0.5], normalised)
    /// with a slightly green-biased white colour, and <c>updateStarGeometry</c> turns each into a
    /// 16-36 unit quad spanned by <c>at x Z</c> and <c>at x left</c>. <c>LLDrawPoolWLSky::renderStarsDeferred</c>
    /// draws them with the bloom texture, additive with alpha (BT_ADD_WITH_ALPHA), rotated by
    /// <c>time * 0.01</c> degrees about the up axis, after the sun and moon (which hide the stars behind
    /// them through depth) and before the clouds; never into reflection-probe captures. The star
    /// pass reuses the sky program (its <c>uStarPassVertex</c> branch) so the fragment can apply the
    /// same cloud layer and sun/moon coverage the sky pass computes; it is skipped entirely while
    /// <c>star_brightness / 500</c> is below 0.001, as the viewer does.
    /// </summary>
    public sealed partial class WorldViewport
    {
        internal const int StarCount = 1000;
        internal const float StarDomeRadius = 15000f;
        internal const int StarVertexFloats = 9;
        private const int StarRandomSeed = 0x57A25;

        private int _skyAlphaLocation = -1;
        private int _skyMoonBrightnessLocation = -1;
        private int _skyStarTextureLocation = -1;
        private int _skyStarTexturedLocation = -1;
        private int _skyStarAlphaLocation = -1;
        private int _skyStarPassVertexLocation = -1;
        private int _skyStarViewProjectionLocation = -1;
        private int _skyStarRotationLocation = -1;
        private int _skyStarTwinkleTimeLocation = -1;
        private uint _starVertexArray;
        private uint _starVertexBuffer;
        private bool _starResourcesFailed;
        private float _environmentMoonBrightness = 0.5f;
        private Guid _environmentBloomTextureId;
        private long _starPassDraws;

        /// <summary>
        /// Builds the star quads in render space (Y up), nine floats per vertex: position (dome
        /// radius), texture coordinate and RGBA colour; six vertices per star. Ports
        /// <c>LLVOWLSky::initStars</c> and <c>updateStarGeometry</c>, with a fixed seed in place of
        /// <c>ll_frand</c> so captures are deterministic.
        /// </summary>
        internal static float[] BuildStarVertices(int seed = StarRandomSeed)
        {
            var random = new Random(seed);
            var vertices = new float[StarCount * 6 * StarVertexFloats];
            var positions = new Vector3[StarCount];
            var colors = new Vector4[StarCount];
            for (var star = 0; star < StarCount; star++)
            {
                // initStars: SL coordinates (Z up); only the top half of the dome.
                var x = (float)random.NextDouble() - 0.5f;
                var y = (float)random.NextDouble() - 0.5f;
                var z = (float)random.NextDouble() / 2f;
                var direction = new Vector3(x, y, z);
                direction = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : Vector3.UnitZ;
                positions[star] = direction * StarDomeRadius;
                _ = random.NextDouble(); // intensity: only feeds the twinkle alpha the deferred shader ignores
                var red = 0.75f + (float)random.NextDouble() * 0.25f;
                var blue = 0.75f + (float)random.NextDouble() * 0.25f;
                colors[star] = new Vector4(red, 1f, blue, 1f);
            }

            ReadOnlySpan<Vector2> uvs = [new(1, 0), new(1, 1), new(0, 1), new(1, 0), new(0, 1), new(0, 0)];
            var offset = 0;
            for (var star = 0; star < StarCount; star++)
            {
                var position = positions[star];
                var at = Vector3.Normalize(position);
                // Not normalised in the official either: stars shrink toward the zenith.
                var left = Vector3.Cross(at, Vector3.UnitZ);
                var up = Vector3.Cross(at, left);
                var scale = 16f + (float)random.NextDouble() * 20f;
                left *= scale;
                up *= scale;
                Span<Vector3> corners =
                [
                    position,
                    position + up,
                    position + left + up,
                    position,
                    position + left + up,
                    position + left,
                ];
                for (var corner = 0; corner < 6; corner++)
                {
                    var render = SecondLifeToRender(corners[corner]);
                    vertices[offset++] = render.X;
                    vertices[offset++] = render.Y;
                    vertices[offset++] = render.Z;
                    vertices[offset++] = uvs[corner].X;
                    vertices[offset++] = uvs[corner].Y;
                    vertices[offset++] = colors[star].X;
                    vertices[offset++] = colors[star].Y;
                    vertices[offset++] = colors[star].Z;
                    vertices[offset++] = colors[star].W;
                }
            }

            return vertices;

            static Vector3 SecondLifeToRender(Vector3 value) => new(value.X, value.Z, -value.Y);
        }

        private void InitializeSkyStarLocations(OpenGlApi api)
        {
            _skyAlphaLocation = api.GetUniformLocation(_skyProgram, "uSkyAlpha");
            _skyMoonBrightnessLocation = api.GetUniformLocation(_skyProgram, "uMoonBrightness");
            _skyStarTextureLocation = api.GetUniformLocation(_skyProgram, "uStarTexture");
            _skyStarTexturedLocation = api.GetUniformLocation(_skyProgram, "uStarTextured");
            _skyStarAlphaLocation = api.GetUniformLocation(_skyProgram, "uStarAlpha");
            _skyStarPassVertexLocation = api.GetUniformLocation(_skyProgram, "uStarPassVertex");
            _skyStarViewProjectionLocation = api.GetUniformLocation(_skyProgram, "uStarViewProjection");
            _skyStarRotationLocation = api.GetUniformLocation(_skyProgram, "uStarRotation");
            _skyStarTwinkleTimeLocation = api.GetUniformLocation(_skyProgram, "uStarTwinkleTime");
            _starResourcesFailed = false;
        }

        private bool EnsureStarResources(OpenGlApi api)
        {
            if (_starVertexArray != 0)
            {
                return true;
            }

            if (_starResourcesFailed)
            {
                return false;
            }

            var vertices = BuildStarVertices();
            api.GenVertexArrays(1, out _starVertexArray);
            api.BindVertexArray(_starVertexArray);
            api.GenBuffers(1, out _starVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _starVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertices);
            const int stride = StarVertexFloats * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(5 * sizeof(float)));
            if (_starVertexArray == 0 || _starVertexBuffer == 0)
            {
                _starResourcesFailed = true;
                return false;
            }

            DiagnosticsHub.Record("renderer", "Sky star field created.", new { stars = StarCount });
            return true;
        }

        private void DeleteSkyStarResources(OpenGlApi api)
        {
            if (_starVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _starVertexBuffer);
            }
            if (_starVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _starVertexArray);
            }

            _starVertexBuffer = 0;
            _starVertexArray = 0;
        }

        /// <summary>
        /// Per-draw sky-body uniforms: the probe-capture alpha marker (sky texels 0) and the moon
        /// brightness. Called by DrawSky after binding the sky program.
        /// </summary>
        private void SetSkyBodyUniforms(OpenGlApi api, bool probeCapture)
        {
            api.Uniform1f(_skyAlphaLocation, probeCapture ? 0f : 1f);
            api.Uniform1f(_skyMoonBrightnessLocation, _environmentMoonBrightness);
            api.Uniform1f(_skyStarPassVertexLocation, 0f);
        }

        /// <summary>
        /// Draws the star quads over the finished sky triangle (sky program still bound). Rotation-only
        /// view: the stars sit on the dome around the eye and are pushed to the far plane.
        /// </summary>
        private void DrawSkyStars(OpenGlApi api, Vector3 forward, Vector3 up, float aspect, float verticalFov)
        {
            if (_underwater
                || _environmentStarBrightness < 0.001f
                || _skyStarPassVertexLocation < 0
                || EnsureStarResources(api) == false)
            {
                return;
            }

            var stars = ResolveBlendedTexture(_environmentBloomTextureId, _environmentNextBloomTextureId, _environmentSkyTextureBlend);
            // The sky triangle is done with the next sun texture on this unit
            api.ActiveTexture(OpenGlApi.Texture0 + 7);
            api.BindTexture(OpenGlApi.Texture2D, stars.Next);
            api.Uniform1i(_skyNextStarTextureLocation, 7);
            api.Uniform1f(_skyStarBlendLocation, stars.Blend);
            api.ActiveTexture(OpenGlApi.Texture0 + 5);
            api.BindTexture(OpenGlApi.Texture2D, stars.First);
            api.Uniform1i(_skyStarTextureLocation, 5);
            api.Uniform1i(_skyStarTexturedLocation, stars.First != 0 ? 1 : 0);
            api.Uniform1f(_skyStarAlphaLocation, _environmentStarBrightness);
            var view = Matrix4x4.CreateLookAt(Vector3.Zero, forward, up);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(verticalFov, aspect, 1f, StarDomeRadius * 2f);
            api.UniformMatrix4fv(_skyStarViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(view * projection));
            // gGL.rotatef(gFrameTimeSeconds * 0.01f, 0, 0, 1) is in degrees; the shader clock keeps
            // freezeTime captures still. Twinkle uses sStarTime = elapsed * 0.5.
            api.Uniform1f(_skyStarRotationLocation, _sceneryTimeSeconds * 0.01f * (MathF.PI / 180f));
            api.Uniform1f(_skyStarTwinkleTimeLocation, _sceneryTimeSeconds * 0.5f);
            api.Uniform1f(_skyStarPassVertexLocation, 1f);
            api.BindVertexArray(_starVertexArray);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.One, OpenGlApi.One);
            api.DrawArrays(OpenGlApi.Triangles, 0, StarCount * 6);
            api.Disable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.Uniform1f(_skyStarPassVertexLocation, 0f);
            api.ActiveTexture(OpenGlApi.Texture0);
            _starPassDraws++;
        }
    }
}
