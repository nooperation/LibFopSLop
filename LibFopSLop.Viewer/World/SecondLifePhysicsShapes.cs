using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The physics representation the simulator uses for a prim (LLPhysicsShapeBuilderUtil::PhysicsShapeSpecification).</summary>
    internal enum PhysicsShapeKind : byte
    {
        Invalid,
        UserMesh,
        UserConvex,
        PrimMesh,
        PrimConvex,
        Box,
        Sphere,
        Cylinder,
        Sculpt,
    }

    internal readonly record struct PhysicsShapeSpec(PhysicsShapeKind Kind, Vector3 Center, Vector3 Scale);

    /// <summary>
    /// Develop &gt; Render Metadata &gt; Physics Shapes support: <c>LLPhysicsShapeBuilderUtil::determinePhysicsShape</c>
    /// (llphysicsshapebuilderutil.cpp:47-254), <c>LLVolumeParams::isConvex</c> (llvolume.cpp:4784-4860),
    /// <c>get_physics_detail</c> and the object-cost colour ramp of <c>renderPhysicsShape</c>
    /// (llspatialpartition.cpp:2151-2241).
    /// </summary>
    internal static class SecondLifePhysicsShapes
    {
        public const byte ShapeTypePrim = 0;
        public const byte ShapeTypeNone = 1;
        public const byte ShapeTypeConvexHull = 2;

        private const float ImplicitThresholdHollow = 0.10f;
        private const float ImplicitThresholdPathCut = 0.05f;
        private const float ImplicitThresholdTaper = 0.05f;
        private const float ImplicitThresholdTwist = 0.09f;
        private const float ImplicitThresholdShear = 0.05f;
        private const float CollisionTolerance = 0.1f;
        private const float ConvexificationSize = 2f * CollisionTolerance;
        private const float MinGeometrySize = 0.5f * CollisionTolerance;
        private const float UserMeshConvexificationSize = 0.5f;
        private const float MinConcaveProfileWedge = 0.125f;
        private const float MinConcavePathWedge = 0.111111f;

        private const byte ProfileMask = 0x0F;
        private const byte HoleMask = 0xF0;
        private const byte HoleSame = 0x00;
        private const byte ProfileCircle = 0x00;
        private const byte ProfileSquare = 0x01;
        private const byte ProfileCircleHalf = 0x05;
        private const byte PathLine = 0x10;
        private const byte PathCircle = 0x20;

        /// <summary>settings.xml ObjectCostHighThreshold.</summary>
        public const float CostHighThreshold = 50f;

        /// <summary>settings.xml ObjectCostLowColor / MidColor / HighColor.</summary>
        public static readonly Vector4 CostLowColor = new(0f, 0.5f, 1f, 0.5f);
        public static readonly Vector4 CostMidColor = new(1f, 0.75f, 0f, 0.65f);
        public static readonly Vector4 CostHighColor = new(1f, 0f, 0f, 0.75f);

        /// <summary>drawBoxOutline fallbacks: no decomposition yet (yellow), no prim hull (magenta), hull building (cyan).</summary>
        public static readonly Vector4 MissingDecompositionColor = new(1f, 1f, 0f, 1f);
        public static readonly Vector4 MissingHullColor = new(1f, 0f, 1f, 1f);
        public static readonly Vector4 BuildingHullColor = new(0f, 1f, 1f, 1f);

        /// <summary>LLVolumeLODGroup::getVolumeScaleFromDetail.</summary>
        public static float DetailScale(int detail) => detail switch
        {
            <= 0 => 1f,
            1 => 1.5f,
            2 => 2.5f,
            _ => 4f,
        };

        /// <summary>get_physics_detail (llspatialpartition.cpp:2151-2170).</summary>
        public static int PhysicsDetail(Vector3 scale)
        {
            var detail = 1;
            var average = (scale.X + scale.Y + scale.Z) / 3f;
            if (average > 5f)
            {
                detail++;
                if (average > 25f)
                {
                    detail++;
                }
            }

            return detail;
        }

        /// <summary>renderPhysicsShape's ramp: 1 - exp(-cost / threshold) from low to mid to high.</summary>
        public static Vector4 CostColor(float cost)
        {
            var normalized = 1f - MathF.Exp(-(cost / CostHighThreshold));
            return normalized <= 0.5f
                ? Vector4.Lerp(CostLowColor, CostMidColor, 2f * normalized)
                : Vector4.Lerp(CostMidColor, CostHighColor, 2f * (normalized - 0.5f));
        }

        /// <summary>LLVolumeParams::isConvex (llvolume.cpp:4789-4860).</summary>
        public static bool IsConvex(in WorldVolumeMeshBuilder.VolumeParams volume, bool hasSculptId)
        {
            if (hasSculptId)
            {
                return false;
            }

            var pathLength = volume.PathEnd - volume.PathBegin;
            var hollow = volume.Hollow;
            var pathType = (byte)(volume.PathCurve & 0xF0);
            if (pathLength > MinConcavePathWedge
                && (volume.Twist != volume.TwistBegin || (hollow > 0f && pathType != PathLine)))
            {
                return false;
            }

            var profileLength = volume.ProfileEnd - volume.ProfileBegin;
            var sameHole = hollow == 0f || (volume.ProfileCurve & HoleMask) == HoleSame;
            var minProfileWedge = MinConcaveProfileWedge;
            var profileType = (byte)(volume.ProfileCurve & ProfileMask);
            if (profileType == ProfileCircleHalf)
            {
                minProfileWedge = 2f * MinConcaveProfileWedge;
            }

            var convexProfile = ((profileLength == 1f || profileLength <= 0.5f) && hollow == 0f)
                || (profileLength <= minProfileWedge && sameHole);
            if (convexProfile == false)
            {
                return false;
            }

            if (pathType == PathLine)
            {
                return true;
            }

            if (pathLength < 1f && pathLength > 0.5f)
            {
                return false;
            }

            if (profileType == ProfileCircleHalf)
            {
                return true;
            }

            return pathLength <= MinConcavePathWedge;
        }

        /// <summary>LLPhysicsShapeBuilderUtil::determinePhysicsShape.</summary>
        public static PhysicsShapeSpec Determine(
            in WorldVolumeMeshBuilder.VolumeParams volume,
            Vector3 scale,
            bool isMesh,
            bool isSculpt,
            bool hasDecomposition,
            bool forceConvex)
        {
            var specScale = scale;
            var average = (scale.X + scale.Y + scale.Z) / 3f;
            var minSizeCounts = 0;
            for (var axis = 0; axis < 3; axis++)
            {
                if (scale[axis] < ConvexificationSize)
                {
                    minSizeCounts++;
                }
            }

            var profileComplete = volume.ProfileBegin <= ImplicitThresholdPathCut / average
                && volume.ProfileEnd >= 1f - (ImplicitThresholdPathCut / average);
            var pathComplete = volume.PathBegin <= ImplicitThresholdPathCut / average
                && volume.PathEnd >= 1f - (ImplicitThresholdPathCut / average);
            var simpleParams = volume.Hollow <= ImplicitThresholdHollow / average
                && MathF.Abs(volume.ShearX) <= ImplicitThresholdShear / average
                && MathF.Abs(volume.ShearY) <= ImplicitThresholdShear / average
                && isMesh == false
                && isSculpt == false;
            var profileType = (byte)(volume.ProfileCurve & ProfileMask);
            var pathType = (byte)(volume.PathCurve & 0xF0);
            if (simpleParams && profileComplete)
            {
                var noTaper = MathF.Abs(volume.ScaleX - 1f) <= ImplicitThresholdTaper / average
                    && MathF.Abs(volume.ScaleY - 1f) <= ImplicitThresholdTaper / average;
                var noTwist = MathF.Abs(volume.TwistBegin) <= ImplicitThresholdTwist / average
                    && MathF.Abs(volume.Twist) <= ImplicitThresholdTwist / average;
                if (profileType == ProfileSquare && pathType == PathLine && noTaper && noTwist)
                {
                    if (pathComplete)
                    {
                        return new PhysicsShapeSpec(PhysicsShapeKind.Box, Vector3.Zero, specScale);
                    }

                    specScale = new Vector3(
                        MathF.Max(scale.X, MinGeometrySize),
                        MathF.Max(scale.Y, MinGeometrySize),
                        MathF.Max(scale.Z * (volume.PathEnd - volume.PathBegin), MinGeometrySize));
                    return new PhysicsShapeSpec(
                        PhysicsShapeKind.Box,
                        new Vector3(0f, 0f, 0.5f * scale.Z * (volume.PathEnd + volume.PathBegin - 1f)),
                        specScale);
                }

                if (pathComplete
                    && profileType == ProfileCircleHalf
                    && pathType == PathCircle
                    && MathF.Abs(volume.TaperX) <= ImplicitThresholdTaper / average
                    && noTwist)
                {
                    if (scale.X == scale.Z && scale.Y == scale.Z)
                    {
                        return new PhysicsShapeSpec(PhysicsShapeKind.Sphere, Vector3.Zero, scale);
                    }

                    if (minSizeCounts > 1)
                    {
                        return new PhysicsShapeSpec(PhysicsShapeKind.Box, Vector3.Zero, ShrinkSmallAxes(specScale));
                    }
                }

                if (scale.X == scale.Y
                    && profileType == ProfileCircle
                    && pathType == PathLine
                    && volume.ProfileBegin <= ImplicitThresholdPathCut / average
                    && volume.ProfileEnd >= 1f - (ImplicitThresholdPathCut / average)
                    && noTaper)
                {
                    if (minSizeCounts > 1)
                    {
                        return new PhysicsShapeSpec(PhysicsShapeKind.Box, Vector3.Zero, ShrinkSmallAxes(specScale));
                    }

                    var length = (volume.PathEnd - volume.PathBegin) * scale.Z;
                    return new PhysicsShapeSpec(
                        PhysicsShapeKind.Cylinder,
                        new Vector3(0f, 0f, 0.5f * (volume.PathBegin + volume.PathEnd - 1f) * scale.Z),
                        new Vector3(specScale.X, specScale.X, length));
                }
            }

            if (minSizeCounts == 3 || (pathComplete && profileComplete && pathType == PathLine && minSizeCounts > 1))
            {
                return new PhysicsShapeSpec(PhysicsShapeKind.Box, Vector3.Zero, scale);
            }

            if (minSizeCounts == 1 && average > 3f)
            {
                specScale = Vector3.Max(specScale, new Vector3(CollisionTolerance));
            }

            PhysicsShapeKind kind;
            if (forceConvex)
            {
                kind = PhysicsShapeKind.UserConvex;
            }
            else if (IsConvex(volume, isMesh || isSculpt) || minSizeCounts > 1)
            {
                kind = PhysicsShapeKind.PrimConvex;
            }
            else if (isMesh)
            {
                kind = (scale.X < UserMeshConvexificationSize
                        || scale.Y < UserMeshConvexificationSize
                        || scale.Z < UserMeshConvexificationSize)
                    && hasDecomposition == false
                        ? PhysicsShapeKind.PrimConvex
                        : PhysicsShapeKind.UserMesh;
            }
            else if (isSculpt)
            {
                kind = PhysicsShapeKind.Sculpt;
            }
            else
            {
                kind = PhysicsShapeKind.PrimMesh;
            }

            return new PhysicsShapeSpec(kind, Vector3.Zero, specScale);
        }

        private static Vector3 ShrinkSmallAxes(Vector3 scale)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                if (scale[axis] < ConvexificationSize)
                {
                    scale[axis] *= 0.75f;
                }
            }

            return scale;
        }
    }
}
