using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The camera arithmetic of the world layer (<c>WorldViewport.WorldLayer.cs</c>).</summary>
    internal static class WorldLayerMath
    {
        /// <summary>
        /// The camera <paramref name="frames"/> frames ahead if it goes on moving and turning as from
        /// <paramref name="before"/> to <paramref name="now"/>, at most so far.
        /// </summary>
        public static WorldCameraPose Lead(in WorldCameraPose before, in WorldCameraPose now, float frames, float maximumMetres, float maximumRadians)
        {
            var step = (now.Eye - before.Eye) * frames;
            var length = step.Length();
            if (length > maximumMetres)
            {
                step *= maximumMetres / length;
            }

            var focus = now.Focus - now.Eye;
            var distance = focus.Length();
            var turn = Quaternion.Normalize(Orientation(now) * Quaternion.Conjugate(Orientation(before)));
            if (turn.W < 0f)
            {
                turn = -turn;
            }

            var axis = new Vector3(turn.X, turn.Y, turn.Z);
            var sine = axis.Length();
            var up = now.Up;
            if (sine > 1e-6f)
            {
                var angle = MathF.Min(2f * MathF.Atan2(sine, turn.W) * frames, maximumRadians);
                var lead = Quaternion.CreateFromAxisAngle(axis / sine, angle);
                focus = Vector3.Transform(focus, lead);
                up = Vector3.Transform(up, lead);
            }

            var eye = now.Eye + step;
            return new WorldCameraPose(eye, eye + (Vector3.Normalize(focus) * distance)) { Up = up };
        }

        /// <summary>
        /// How far two cameras are apart for one picture to stand in for both: 1 is as far as it may be, by whichever is
        /// worse of the movement and the turn.
        /// </summary>
        public static float Drift(in WorldCameraPose left, in WorldCameraPose right, float metres, float radians)
        {
            var turned = Vector3.Distance(Vector3.Normalize(left.Focus - left.Eye), Vector3.Normalize(right.Focus - right.Eye));
            var rolled = Vector3.Distance(left.Up, right.Up);
            return MathF.Max(Vector3.Distance(left.Eye, right.Eye) / metres, MathF.Max(turned, rolled) / radians);
        }

        public const float FewestMetres = 0.04f;
        public const float MostMetres = 0.6f;

        /// <summary>Until a picture was measured, or where none can be.</summary>
        public const float UsualMetres = 0.12f;

        /// <summary>The widest gap beside a close thing, as an angle (radians): some 20 pixels of 900.</summary>
        private const float WidestGap = 0.024f;

        /// <summary>This share of the picture may have wider ones.</summary>
        private const float WiderGapsShare = 0.06f;

        /// <summary>
        /// How far the camera may go while one picture is drawn. Behind an edge at one distance with something at another a moving camera opens
        /// a gap that nothing can fill, as wide as it went times the difference of 1 / distance. <paramref name="tilesByGap"/> counts
        /// the tiles of the picture by the largest such difference in them, in 256 steps up to 1 / metre.
        /// </summary>
        public static float MetresFor(ReadOnlySpan<int> tilesByGap, int tiles)
        {
            var wider = 0;
            for (var gap = tilesByGap.Length - 1; gap > 0; gap--)
            {
                wider += tilesByGap[gap];
                if (wider > tiles * WiderGapsShare)
                {
                    return Math.Clamp(WidestGap * (tilesByGap.Length - 1) / gap, FewestMetres, MostMetres);
                }
            }

            return MostMetres;
        }

        /// <summary>The frames a picture may take for a camera that goes <paramref name="metres"/> a frame, so that it goes at most so far meanwhile.</summary>
        public static int SlicesFor(float metres, float mostMetres, int usual)
        {
            return metres <= 0f ? usual : (int)Math.Clamp(mostMetres / metres, 1f, usual);
        }

        /// <summary>
        /// The frames a picture is drawn over and the frames its camera is ahead, for a camera that drifts
        /// <paramref name="drift"/> a frame. A fast one takes <paramref name="fewest"/> frames and the middle of the time the
        /// picture is shown; a slow one takes longer, and the picture lasts from one end of what it may be off to the other.
        /// </summary>
        public static (int Frames, float Lead) PlanPicture(float drift, int fewest, int most)
        {
            if (drift <= 0f)
            {
                return (fewest, fewest * 1.5f);
            }

            var reach = 1f / drift;
            var frames = (int)Math.Clamp(reach * 0.6f, fewest, Math.Max(fewest, most));
            return (frames, frames + MathF.Max(reach, frames * 0.5f));
        }

        /// <summary>The rotation from the axes to the camera's right, up and back.</summary>
        private static Quaternion Orientation(in WorldCameraPose pose)
        {
            var back = Vector3.Normalize(pose.Eye - pose.Focus);
            var right = Vector3.Cross(pose.Up, back);
            if (right.LengthSquared() < 1e-8f)
            {
                right = Vector3.Cross(MathF.Abs(back.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, back);
            }

            right = Vector3.Normalize(right);
            var up = Vector3.Cross(back, right);
            return Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                back.X, back.Y, back.Z, 0f,
                0f, 0f, 0f, 1f));
        }
    }
}
