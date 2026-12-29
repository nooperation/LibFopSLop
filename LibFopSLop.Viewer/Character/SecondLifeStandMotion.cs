using System;
using System.Collections.Generic;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// LLKeyframeStandMotion (llcharacter/llkeyframestandmotion.cpp:40-335): the built-in stand and crouch motions plant
    /// each foot on the ground under it. Two frames after activation the hip and knee rotations are captured as the
    /// solver's base pose; from then on, every update projects each ankle onto the ground under it (land or the
    /// simulator's foot collision plane), solves the hip/knee chain from the base pose so the ankle reaches that point
    /// (LLJointSolverRP3, pole +X, b-axis (±0.05, 1, 0)), and turns the ankle to the ground normal. The results replace
    /// the stand motion's own hip, knee and ankle joint states. All math is in the avatar's local frame (Z up).
    /// </summary>
    public static class SecondLifeStandMotion
    {
        /// <summary>Frames the keyframe motion runs before the solvers capture their base pose (mFrameNum == 2).</summary>
        public const int SetupFrame = 2;

        /// <summary>MIN_REQUIRED_PIXEL_AREA_KEYFRAME (llkeyframemotion.h:49).</summary>
        public const float MinimumPixelArea = 40f;

        /// <summary>resolveStepHeightGlobal's allowance for the simulator's foot plane error (llworld.cpp:574).</summary>
        public const float FootPlaneAllowance = 0.05f;

        /// <summary>
        /// LLVOAvatar::getGround over LLWorld::resolveStepHeightGlobal (llworld.cpp:532-590) for a point already known to
        /// be inside a region: the vertical segment from 1 m above to 1 m below <paramref name="point"/> hits the land at
        /// <paramref name="landHeight"/>, unless the avatar's foot plane (normal xyz, distance w, same frame; zero = none)
        /// is met first, in which case the hit sits on the segment at the plane's (vertical) distance plus 0.05 m.
        /// </summary>
        public static (Vector3 Position, Vector3 Normal) ResolveGround(Vector3 point, float landHeight, Vector3 landNormal, Vector4 footPlane)
            => ResolveGround(point, landHeight, landNormal, footPlane, 1f);

        /// <summary>
        /// <see cref="ResolveGround(Vector3, float, Vector3, Vector4)"/> over a segment of <paramref name="halfLength"/>
        /// above and below the point; <c>LLVOAvatar::resolveHeightGlobal</c> (the footstep test) uses 0.5 m.
        /// </summary>
        public static (Vector3 Position, Vector3 Normal) ResolveGround(Vector3 point, float landHeight, Vector3 landNormal, Vector4 footPlane, float halfLength)
        {
            var segmentLength = 2f * halfLength;
            var top = point.Z + halfLength;
            var landDistance = (top - landHeight) / segmentLength;
            var position = new Vector3(point.X, point.Y, landHeight);
            var normal = landNormal;
            if (footPlane != Vector4.Zero)
            {
                var planeNormal = new Vector3(footPlane.X, footPlane.Y, footPlane.Z);
                var start = new Vector3(point.X, point.Y, top);
                var planeDistance = Math.Clamp((Vector3.Dot(start, planeNormal) - footPlane.W + FootPlaneAllowance) / segmentLength, 0f, 1f);
                if (planeDistance < landDistance)
                {
                    position = new Vector3(point.X, point.Y, top - planeDistance * segmentLength);
                    normal = planeNormal;
                }
            }

            return (position, normal);
        }

        public static readonly Vector3 PoleVector = Vector3.UnitX;
        public static readonly Vector3 LeftBAxis = new(0.05f, 1f, 0f);
        public static readonly Vector3 RightBAxis = new(-0.05f, 1f, 0f);

        private static readonly HashSet<Guid> s_standMotions =
        [
            new("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f"), // stand
            new("15468e00-3400-bb66-cecc-646d7c14458e"), // stand_1
            new("370f3a20-6ca6-9971-848c-9a01bc42ae3c"), // stand_2
            new("42b46214-4b44-79ae-deb8-0df61424ff4b"), // stand_3
            new("f22fed8b-a5ed-2c93-64d5-bdd8b93c889f"), // stand_4
            new("201f3fdf-cb1f-dbec-201f-7333e328ae7c"), // crouch
        ];

        /// <summary>The ids LLVOAvatar registers with LLKeyframeStandMotion::create (llvoavatar.cpp:1237-1267).</summary>
        public static bool IsStandMotion(Guid id) => s_standMotions.Contains(id);

        /// <summary>
        /// One leg of LLKeyframeStandMotion::onUpdate. <paramref name="offsetToKnee"/> and <paramref name="offsetToAnkle"/>
        /// are the knee and ankle positions in their parent joint's (scaled) frame; <paramref name="ankleLocal"/> is the
        /// ankle's current local rotation. Returns the new hip, knee and ankle local rotations.
        /// </summary>
        public static (Quaternion Hip, Quaternion Knee, Quaternion Ankle) SolveLeg(
            Quaternion pelvisWorld,
            Vector3 hipPosition,
            Quaternion hipBase,
            Quaternion kneeBase,
            Vector3 offsetToKnee,
            Vector3 offsetToAnkle,
            Quaternion ankleLocal,
            Vector3 goal,
            Vector3 groundNormal,
            Vector3 bAxis)
        {
            var (hip, knee) = SolveRp3(pelvisWorld, hipPosition, hipBase, kneeBase, offsetToKnee, offsetToAnkle, goal, PoleVector, bAxis);

            // Make the ankle conform to the ground: keep its forward heading, take the ground normal as up.
            var kneeWorld = Row(knee, Row(hip, pelvisWorld));
            var ankleWorld = Row(ankleLocal, kneeWorld);
            var direction = Vector3.Transform(Vector3.UnitX, ankleWorld);
            var up = groundNormal.LengthSquared() > 1e-12f ? Vector3.Normalize(groundNormal) : Vector3.UnitZ;
            var left = Vector3.Cross(up, direction);
            if (left.LengthSquared() < 1e-12f)
            {
                return (hip, knee, ankleLocal);
            }

            left = Vector3.Normalize(left);
            direction = Vector3.Cross(left, up);
            var planted = SecondLifeTargetingMotionBasis(direction, left, up);
            return (hip, knee, Row(planted, Quaternion.Conjugate(kneeWorld)));
        }

        /// <summary>
        /// LLJointSolverRP3::solve (lljointsolverrp3.cpp:141-330) with mTwist 0: resets A and B to their base rotations,
        /// bends B so |AC| equals |AG|, swings the chain onto the goal and rolls it so the b-axis plane contains the pole.
        /// Returns A's and B's local rotations.
        /// </summary>
        public static (Quaternion A, Quaternion B) SolveRp3(
            Quaternion parentWorld,
            Vector3 aPosition,
            Quaternion aBase,
            Quaternion bBase,
            Vector3 offsetAB,
            Vector3 offsetBC,
            Vector3 goal,
            Vector3 poleLocal,
            Vector3 bAxis)
        {
            var aWorld = Row(aBase, parentWorld);
            var bWorld = Row(bBase, aWorld);
            var bPosition = aPosition + Vector3.Transform(offsetAB, aWorld);
            var cPosition = bPosition + Vector3.Transform(offsetBC, bWorld);
            var poleVector = Vector3.Transform(poleLocal, parentWorld);

            var abVector = bPosition - aPosition;
            var bcVector = cPosition - bPosition;
            var agVector = goal - aPosition;
            var abLength = abVector.Length();
            var bcLength = bcVector.Length();
            var agLength = agVector.Length();
            if (abLength < 1e-6f || bcLength < 1e-6f || agLength < 1e-6f)
            {
                return (aBase, bBase);
            }

            // mbUseBAxis: the bend plane normal is the b-axis carried by B's world rotation.
            var abcNormal = Vector3.Transform(bAxis, bWorld);
            var bendAngle = AngleBetween(abVector, bcVector);
            var bendAxis = Vector3.Cross(abVector, bcVector);
            if (bendAxis.LengthSquared() < 0.001f)
            {
                bendAxis = Vector3.Cross(poleVector, abVector);
            }

            bendAxis = Vector3.Normalize(bendAxis);
            var cosTheta = Math.Clamp(
                (agLength * agLength - abLength * abLength - bcLength * bcLength) / (2f * abLength * bcLength),
                -1f,
                1f);
            var theta = MathF.Acos(cosTheta);
            var bRotation = Quaternion.CreateFromAxisAngle(bendAxis, theta - bendAngle);
            bcVector = Vector3.Transform(bcVector, bRotation);
            var acVector = abVector + bcVector;

            var swing = ShortestArc(acVector, agVector);
            abcNormal = Vector3.Transform(abcNormal, swing);
            if (AreParallel(agVector, poleVector, 0.001f))
            {
                return (aBase, bBase);
            }

            var apgNormal = Vector3.Normalize(Vector3.Cross(poleVector, agVector));
            var roll = Quaternion.Identity;
            if (AreParallel(abcNormal, apgNormal, 0.001f))
            {
                if (Vector3.Dot(abcNormal, apgNormal) < 0f)
                {
                    roll = Quaternion.CreateFromAxisAngle(Vector3.Normalize(agVector), MathF.PI);
                }
            }
            else
            {
                roll = ShortestArc(abcNormal, apgNormal);
            }

            var aRotation = Row(swing, roll);
            var bWorldSolved = Row(bWorld, bRotation);
            var aWorldSolved = Row(aWorld, aRotation);
            // B's world rotation is set while A is still at its base rotation (setWorldRotation stores it locally).
            return (Row(aWorldSolved, Quaternion.Conjugate(parentWorld)), Row(bWorldSolved, Quaternion.Conjugate(aWorld)));
        }

        /// <summary>LLQuaternion::shortestArc (llquaternion.cpp:452-492), including its unnormalized inputs.</summary>
        public static Quaternion ShortestArc(Vector3 a, Vector3 b)
        {
            var ab = Vector3.Dot(a, b);
            var c = Vector3.Cross(a, b);
            var cc = Vector3.Dot(c, c);
            if (ab * ab + cc != 0f)
            {
                if (cc > 0f)
                {
                    var s = MathF.Sqrt(ab * ab + cc) + ab;
                    var m = 1f / MathF.Sqrt(cc + s * s);
                    return new Quaternion(c.X * m, c.Y * m, c.Z * m, s * m);
                }

                if (ab < 0f)
                {
                    var d = a - b;
                    var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
                    return length > 1e-6f
                        ? new Quaternion(-d.Y / length, d.X / length, 0f, 0f)
                        : new Quaternion(1f, 0f, 0f, 0f);
                }
            }

            return Quaternion.Identity;
        }

        /// <summary>v3math.h angle_between: atan2(|a x b|, a . b).</summary>
        public static float AngleBetween(Vector3 a, Vector3 b)
        {
            var dot = Vector3.Dot(a, b);
            return MathF.Atan2(Vector3.Cross(a, b).Length(), dot == -0f ? 0f : dot);
        }

        /// <summary>v3math.h are_parallel: the normalized dot within epsilon of ±1.</summary>
        public static bool AreParallel(Vector3 a, Vector3 b, float epsilon)
        {
            if (a.LengthSquared() < 1e-20f || b.LengthSquared() < 1e-20f)
            {
                return true;
            }

            return 1f - MathF.Abs(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b))) < epsilon;
        }

        /// <summary>LLQuaternion row composition: <paramref name="first"/> then <paramref name="second"/>.</summary>
        private static Quaternion Row(Quaternion first, Quaternion second) => SecondLifeConstraintSolver.ComposeRow(first, second);

        /// <summary><c>LLQuaternion(x_axis, y_axis, z_axis)</c>: the rotation whose rows are the given axes.</summary>
        private static Quaternion SecondLifeTargetingMotionBasis(Vector3 x, Vector3 y, Vector3 z)
            => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                x.X, x.Y, x.Z, 0f,
                y.X, y.Y, y.Z, 0f,
                z.X, z.Y, z.Z, 0f,
                0f, 0f, 0f, 1f)));
    }

    /// <summary>
    /// Per-avatar LLKeyframeStandMotion state for one stand motion instance. The sampling pass (possibly a worker thread)
    /// records the stand's keyframe hip/knee/ankle rotations and substitutes the last solve; the main thread solves after
    /// the pose is built, so the ground lookup never runs off the UI thread.
    /// </summary>
    public sealed class SecondLifeStandState
    {
        public Guid StandId;
        public long StartedTimestamp;
        public int Frame;
        public bool HasResult;

        /// <summary>True when this tick's sampling saw the stand motion; the main-thread update clears it.</summary>
        public bool KeySampled;
        public Quaternion KeyHipLeft;
        public Quaternion KeyKneeLeft;
        public Quaternion KeyAnkleLeft;
        public Quaternion KeyHipRight;
        public Quaternion KeyKneeRight;
        public Quaternion KeyAnkleRight;
        public Quaternion HipLeftBase;
        public Quaternion KneeLeftBase;
        public Quaternion HipRightBase;
        public Quaternion KneeRightBase;
        public Quaternion HipLeft;
        public Quaternion KneeLeft;
        public Quaternion AnkleLeft;
        public Quaternion HipRight;
        public Quaternion KneeRight;
        public Quaternion AnkleRight;

        /// <summary>Diagnostics: how far below the animated ankle each ground target was on the last update.</summary>
        public float LeftDrop;
        public float RightDrop;
    }
}
