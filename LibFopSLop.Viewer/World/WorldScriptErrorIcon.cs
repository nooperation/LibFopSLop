using System.Numerics;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One object currently showing the script error icon; timestamps are <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
    /// <param name="ObjectId">The object the icon floats over (the agent's avatar for a HUD attachment's error).</param>
    /// <param name="CreatedTimestamp">When the icon appeared; drives the bounce-in.</param>
    /// <param name="RestartedTimestamp">The latest error from the object; the 15 s life counts from here.</param>
    public readonly record struct WorldScriptErrorIconEntry(Guid ObjectId, long CreatedTimestamp, long RestartedTimestamp);

    /// <summary>
    /// The script error icon (<c>LLHUDIcon</c>, official <c>newview/llhudicon.cpp</c>), set on the object whose debug-channel
    /// message reached the Script Debug window (<c>LLViewerObject::setIcon</c>, <c>llviewerobject.cpp:6299-6312</c>).
    /// Pure placement, size and fade rules; the renderer draws it in the name-tag/hover-text quad pass.
    /// </summary>
    public static class WorldScriptErrorIcon
    {
        /// <summary>ANIM_TIME: the bounce-in lasts 0.4 s from creation.</summary>
        public const float AnimationSeconds = 0.4f;

        /// <summary>DIST_START_FADE / DIST_END_FADE: alpha falls from 1 to 0 between 15 and 30 m from the camera.</summary>
        public const float FadeStartDistance = 15f;

        public const float FadeEndDistance = 30f;

        /// <summary>MAX_VISIBLE_TIME: the icon dies 15 s after the last error from its object.</summary>
        public const float VisibleSeconds = 15f;

        /// <summary>FADE_OUT_TIME: alpha falls to 0 over the last second of the life.</summary>
        public const float FadeOutSeconds = 1f;

        /// <summary><c>setScale(0.03f)</c>: the icon's height as a fraction of the window height.</summary>
        public const float WindowHeightFraction = 0.03f;

        private static readonly Lazy<WorldTextureAsset?> s_asset = new(Decode);

        /// <summary>
        /// The official <c>skins/default/textures/script_error.j2c</c>, decoded once with the in-tree JPEG 2000 decoder; null if the
        /// embedded codestream is missing or fails to decode (no icon is drawn then).
        /// </summary>
        public static WorldTextureAsset? Asset => s_asset.Value;

        /// <summary><c>calc_bouncy_animation</c>: rises from 0, overshoots past 1 and returns to exactly 1 at <paramref name="x"/> = 1.</summary>
        public static float Bounce(float x)
        {
            return (-MathF.Cos((x * MathF.PI * 2.5f) - (MathF.PI * 0.5f)) * (0.4f + (x * -0.1f))) + (x * 1.3f);
        }

        /// <summary>Size multiplier for the bounce-in; 1 once <see cref="AnimationSeconds"/> have passed since creation.</summary>
        public static float ScaleFactor(float secondsSinceCreated)
        {
            return secondsSinceCreated < AnimationSeconds
                ? MathF.Max(0f, Bounce(MathF.Max(0f, secondsSinceCreated) / AnimationSeconds))
                : 1f;
        }

        /// <summary>Distance fade times the end-of-life fade; 0 once the icon has expired.</summary>
        public static float Alpha(float distance, float secondsSinceRestart)
        {
            if (secondsSinceRestart > VisibleSeconds)
            {
                return 0f;
            }

            var alpha = ClampRescale(distance, FadeStartDistance, FadeEndDistance, 1f, 0f);
            if (secondsSinceRestart > VisibleSeconds - FadeOutSeconds)
            {
                alpha *= ClampRescale(secondsSinceRestart, VisibleSeconds - FadeOutSeconds, VisibleSeconds, 1f, 0f);
            }

            return alpha;
        }

        /// <summary>
        /// The icon's anchor (bottom centre of the quad), all in one frame: above the object's render position by 1.2 × half
        /// its extent along the camera up axis (the extent measured through its oriented box), then pulled toward the camera by
        /// 1.1 × the drawable radius (<c>LLHUDIcon::render</c>, <c>llhudicon.cpp:93-108</c>).
        /// </summary>
        public static Vector3 Anchor(
            Vector3 objectPosition,
            Quaternion objectRotation,
            Vector3 objectScale,
            float drawableRadius,
            Vector3 cameraUp,
            Vector3 cameraPosition)
        {
            // icon_relative_pos = camera up * ~rotation: the up axis in the object's frame.
            var relative = Vector3.Abs(Vector3.Transform(cameraUp, Quaternion.Conjugate(objectRotation)));
            var distanceScale = MathF.Min(
                SafeRatio(objectScale.X, relative.X),
                MathF.Min(SafeRatio(objectScale.Y, relative.Y), SafeRatio(objectScale.Z, relative.Z)));
            if (float.IsFinite(distanceScale) == false)
            {
                distanceScale = 0f;
            }

            var position = objectPosition + (cameraUp * (0.5f * distanceScale * 1.2f));
            var toCamera = cameraPosition - position;
            var length = toCamera.Length();
            return length > 1e-5f ? position + (toCamera / length * (drawableRadius * 1.1f)) : position;
        }

        /// <summary>The camera's true up axis (orthogonal to the view direction), as <c>LLViewerCamera::getUpAxis</c> returns.</summary>
        public static Vector3 CameraUpAxis(Vector3 eye, Vector3 focus, Vector3 rollUp)
        {
            var forward = focus - eye;
            if (forward.LengthSquared() < 1e-10f)
            {
                return rollUp;
            }

            forward = Vector3.Normalize(forward);
            var right = Vector3.Cross(forward, rollUp);
            if (right.LengthSquared() < 1e-10f)
            {
                return rollUp;
            }

            return Vector3.Normalize(Vector3.Cross(Vector3.Normalize(right), forward));
        }

        private static float SafeRatio(float scale, float axis)
        {
            return axis > 1e-6f ? scale / axis : float.PositiveInfinity;
        }

        private static float ClampRescale(float value, float inputStart, float inputEnd, float outputStart, float outputEnd)
        {
            var t = Math.Clamp((value - inputStart) / (inputEnd - inputStart), 0f, 1f);
            return outputStart + ((outputEnd - outputStart) * t);
        }

        private static WorldTextureAsset? Decode()
        {
            try
            {
                using var stream = typeof(WorldScriptErrorIcon).Assembly.GetManifestResourceStream(
                    "LibFopSLop.Avalonia.World.Assets.script_error.j2c");
                if (stream is null)
                {
                    return null;
                }

                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                var bitmap = Jpeg2000Decoder.DecodeRgba(memory.ToArray());
                return bitmap.Width > 0 && bitmap.Height > 0 && bitmap.Rgba.Length == bitmap.Width * bitmap.Height * 4
                    ? new WorldTextureAsset(Guid.Empty, bitmap.Width, bitmap.Height, bitmap.Rgba, HasAlpha: true)
                    : null;
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException)
            {
                return null;
            }
        }
    }
}
