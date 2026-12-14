using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Delta an Edit-window field change represents for a multi-root selection. Position is added to
    /// every root, rotation is a world-space delta applied after each root's own rotation, and scale
    /// is a per-axis factor. The official build floater edits one primary object and then sends every
    /// selected root's transform, which leaves the other roots unchanged (llpanelobject.cpp carries
    /// "BUG: Make work with multiple objects" on sendRotation/sendScale). Applying the primary's delta
    /// to the whole selection is the behaviour builders expect from the manipulators, so the group
    /// editor intentionally goes one step past that known upstream gap.
    /// </summary>
    public readonly record struct ObjectGroupTransformDelta(
        Vector3 Position,
        Quaternion Rotation,
        Vector3 ScaleFactor);

    /// <summary>Builds and applies the group delta used by the multi-root Edit window.</summary>
    public static class ObjectGroupTransform
    {
        public const float MinScale = 0.01f;
        public const float MaxScale = 64f;
        public const float MaxPositionXy = 256f;
        public const float MaxPositionZ = 4096f;

        /// <summary>
        /// Computes the delta between the displayed anchor transform and the requested absolute
        /// transform. The rotation delta is <c>requested * inverse(anchor)</c> in row-vector
        /// composition, i.e. the world rotation that takes the anchor to the requested orientation.
        /// </summary>
        public static bool TryCreateDelta(
            Vector3 anchorPosition,
            Quaternion anchorRotation,
            Vector3 anchorScale,
            Vector3 requestedPosition,
            Quaternion requestedRotation,
            Vector3 requestedScale,
            out ObjectGroupTransformDelta delta,
            out string? error)
        {
            delta = default;
            if (IsFinite(anchorPosition) == false || IsFinite(anchorScale) == false
                || IsFinite(requestedPosition) == false || IsFinite(requestedScale) == false)
            {
                error = "The transform contains a non-finite value.";
                return false;
            }

            if (TryNormalize(anchorRotation, out var normalizedAnchor) == false
                || TryNormalize(requestedRotation, out var normalizedRequested) == false)
            {
                error = "The rotation is not a valid quaternion.";
                return false;
            }

            var factor = new Vector3(
                DivideScale(requestedScale.X, anchorScale.X),
                DivideScale(requestedScale.Y, anchorScale.Y),
                DivideScale(requestedScale.Z, anchorScale.Z));
            if (float.IsFinite(factor.X) == false || float.IsFinite(factor.Y) == false || float.IsFinite(factor.Z) == false)
            {
                error = "The anchor object has a zero scale axis; the scale change cannot be shared.";
                return false;
            }

            // Row-vector composition: anchor * delta == requested, so delta = requested * anchor^-1.
            // System.Numerics Multiply(a, b) is a*b; Quaternion.Conjugate is the inverse for a unit quat.
            var rotationDelta = Quaternion.Multiply(normalizedRequested, Quaternion.Conjugate(normalizedAnchor));
            delta = new ObjectGroupTransformDelta(
                requestedPosition - anchorPosition,
                Quaternion.Normalize(rotationDelta),
                factor);
            error = null;
            return true;
        }

        /// <summary>Applies the delta to one root and validates the resulting region-space transform.</summary>
        public static bool TryApply(
            Vector3 position,
            Quaternion rotation,
            Vector3 scale,
            ObjectGroupTransformDelta delta,
            out Vector3 targetPosition,
            out Quaternion targetRotation,
            out Vector3 targetScale,
            out string? error)
        {
            targetPosition = position + delta.Position;
            targetScale = scale * delta.ScaleFactor;
            targetRotation = Quaternion.Identity;

            if (IsFinite(targetPosition) == false || IsFinite(targetScale) == false)
            {
                error = "The resulting transform contains a non-finite value.";
                return false;
            }

            if (targetPosition.X is < 0 or > MaxPositionXy
                || targetPosition.Y is < 0 or > MaxPositionXy
                || targetPosition.Z is < 0 or > MaxPositionZ)
            {
                error = "The move would put an object outside the region.";
                return false;
            }

            if (targetScale.X is < MinScale or > MaxScale
                || targetScale.Y is < MinScale or > MaxScale
                || targetScale.Z is < MinScale or > MaxScale)
            {
                error = $"The scale change would put an axis outside {MinScale}-{MaxScale} m.";
                return false;
            }

            if (TryNormalize(rotation, out var normalized) == false)
            {
                error = "The object's current rotation is not a valid quaternion.";
                return false;
            }

            // Apply the world delta after each root's own rotation (official row-vector "a * b" order).
            // System.Numerics Multiply(delta, rotation) applies rotation first, then the delta.
            targetRotation = Quaternion.Normalize(Quaternion.Multiply(delta.Rotation, normalized));
            error = null;
            return true;
        }

        private static float DivideScale(float requested, float anchor)
        {
            return MathF.Abs(anchor) < 0.0001f ? float.NaN : requested / anchor;
        }

        private static bool TryNormalize(Quaternion value, out Quaternion normalized)
        {
            var lengthSquared = value.LengthSquared();
            if (float.IsFinite(lengthSquared) == false || lengthSquared < 0.000001f)
            {
                normalized = Quaternion.Identity;
                return false;
            }

            normalized = Quaternion.Normalize(value);
            return true;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
