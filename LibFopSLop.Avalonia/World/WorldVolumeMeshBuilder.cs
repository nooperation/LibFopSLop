using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldVolumeMeshBuilder
    {
        private const byte ProfileMask = 0x0F;
        private const byte PathMask = 0xF0;
        private const byte PathLine = 0x10;
        private const byte PathCircle = 0x20;
        private const byte PathCircle2 = 0x30;
        private const float CutQuantum = 0.00002f;

        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            float animationTime = 0)
        {
            var parameters = EffectiveParameters(worldObject);
            var profile = BuildProfile(parameters);
            var path = BuildPath(parameters);
            if (profile.Count < 2 || path.Count < 2)
            {
                return;
            }

            var hollow = Math.Clamp(parameters.ProfileHollow * CutQuantum, 0, 0.95f);
            FlexibleContext? flexible = worldObject.Flexible is { } flexibleParameters
                ? new FlexibleContext(flexibleParameters, animationTime)
                : null;
            var outer = new Vector3[path.Count, profile.Count];
            var inner = hollow > 0.001f ? new Vector3[path.Count, profile.Count] : null;
            for (var pathIndex = 0; pathIndex < path.Count; pathIndex++)
            {
                var pathPoint = path[pathIndex];
                for (var profileIndex = 0; profileIndex < profile.Count; profileIndex++)
                {
                    var profilePoint = profile[profileIndex];
                    outer[pathIndex, profileIndex] = TransformProfilePoint(pathPoint, profilePoint);
                    if (inner is not null)
                    {
                        var innerProfilePoint = HollowProfilePoint(parameters, profile, profileIndex, profilePoint);
                        inner[pathIndex, profileIndex] = TransformProfilePoint(pathPoint, innerProfilePoint * hollow);
                    }
                }
            }

            for (var pathIndex = 0; pathIndex < path.Count - 1; pathIndex++)
            {
                for (var profileIndex = 0; profileIndex < profile.Count - 1; profileIndex++)
                {
                    AddQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex],
                        outer[pathIndex + 1, profileIndex],
                        outer[pathIndex + 1, profileIndex + 1],
                        outer[pathIndex, profileIndex + 1],
                        objectTransform,
                        Vector4.One,
                        MaterialSlot(firstMaterialSlot, materialCount, profileIndex),
                        flexible);
                    if (inner is not null)
                    {
                        AddQuad(
                            vertices,
                            indices,
                            inner[pathIndex, profileIndex + 1],
                            inner[pathIndex + 1, profileIndex + 1],
                            inner[pathIndex + 1, profileIndex],
                            inner[pathIndex, profileIndex],
                            objectTransform,
                            Vector4.One,
                            MaterialSlot(firstMaterialSlot, materialCount, profile.Count + profileIndex),
                            flexible);
                    }
                }
            }

            var sideCount = profile.Count - 1;
            if (path.IsClosed == false)
            {
                AddPathCap(vertices, indices, outer, inner, path, start: true, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount), flexible);
                AddPathCap(vertices, indices, outer, inner, path, start: false, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount + 1), flexible);
            }
            if (profile.IsClosed == false)
            {
                var firstCutSlot = MaterialSlot(firstMaterialSlot, materialCount, sideCount + 2);
                var lastCutSlot = MaterialSlot(firstMaterialSlot, materialCount, sideCount + 3);
                AddProfileCut(vertices, indices, outer, inner, path, profileIndex: 0, objectTransform, Vector4.One, firstCutSlot, flexible);
                AddProfileCut(vertices, indices, outer, inner, path, profileIndex: profile.Count - 1, objectTransform, Vector4.One, lastCutSlot, flexible);
            }
        }

        private static int MaterialSlot(int firstMaterialSlot, int materialCount, int face)
        {
            return firstMaterialSlot + Math.Clamp(face, 0, Math.Max(0, materialCount - 1));
        }

        private static WorldPrimitiveParameters EffectiveParameters(WorldSceneObject worldObject)
        {
            var parameters = worldObject.Parameters;
            if (parameters != new WorldPrimitiveParameters())
            {
                return parameters;
            }

            return worldObject.Shape switch
            {
                WorldPrimitiveShape.Cylinder => parameters with { ProfileCurve = 0x00 },
                WorldPrimitiveShape.Sphere => parameters with { PathCurve = 0x20, ProfileCurve = 0x05 },
                _ => parameters,
            };
        }

        private static ProfilePoints BuildProfile(WorldPrimitiveParameters parameters)
        {
            var begin = Math.Clamp(parameters.ProfileBegin * CutQuantum, 0, 1);
            var end = Math.Clamp(1 - parameters.ProfileEnd * CutQuantum, begin + 0.001f, 1);
            var profileType = (byte)(parameters.ProfileCurve & ProfileMask);
            var baseSegments = profileType switch
            {
                0x00 => 16,
                0x01 => 4,
                0x02 or 0x03 or 0x04 => 3,
                0x05 => 16,
                _ => 4,
            };
            var segmentCount = Math.Max(1, (int)MathF.Ceiling(baseSegments * (end - begin)));
            var points = new ProfilePoints(
                segmentCount + 1,
                begin <= 0.0001f && end >= 0.9999f,
                begin,
                end);
            for (var index = 0; index <= segmentCount; index++)
            {
                var fraction = points.FractionAt(index);
                points.Add(ProfilePoint(profileType, fraction));
            }

            return points;
        }

        private static Vector2 HollowProfilePoint(
            WorldPrimitiveParameters parameters,
            ProfilePoints profile,
            int profileIndex,
            Vector2 outerPoint)
        {
            var hollowType = (byte)(parameters.ProfileCurve & 0xF0);
            var profileType = hollowType switch
            {
                0x10 => (byte)0x00,
                0x20 => (byte)0x01,
                0x30 => (byte)0x03,
                _ => byte.MaxValue,
            };
            return profileType == byte.MaxValue
                ? outerPoint
                : ProfilePoint(profileType, profile.FractionAt(profileIndex));
        }

        private static Vector2 ProfilePoint(byte profileType, float fraction)
        {
            return profileType switch
            {
                0x00 => CirclePoint(fraction),
                0x01 => PolygonPoint(fraction, 4, MathF.PI / 4),
                0x02 => PolygonPoint(fraction, 3, MathF.PI / 2),
                0x03 => PolygonPoint(fraction, 3, MathF.PI / 2),
                0x04 => RightTrianglePoint(fraction),
                0x05 => HalfCirclePoint(fraction),
                _ => PolygonPoint(fraction, 4, MathF.PI / 4),
            };
        }

        private static Vector2 CirclePoint(float fraction)
        {
            var angle = fraction * MathF.Tau;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 HalfCirclePoint(float fraction)
        {
            var angle = -MathF.PI / 2 + fraction * MathF.PI;
            return new Vector2(MathF.Cos(angle) - 0.5f, MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 PolygonPoint(float fraction, int sides, float rotation)
        {
            var scaled = fraction * sides;
            var side = Math.Min(sides - 1, (int)MathF.Floor(scaled));
            var amount = scaled - side;
            var angle0 = rotation + side * MathF.Tau / sides;
            var angle1 = rotation + (side + 1) * MathF.Tau / sides;
            var first = new Vector2(MathF.Cos(angle0), MathF.Sin(angle0)) * 0.5f;
            var second = new Vector2(MathF.Cos(angle1), MathF.Sin(angle1)) * 0.5f;
            return Vector2.Lerp(first, second, amount);
        }

        private static Vector2 RightTrianglePoint(float fraction)
        {
            Vector2[] points = [new(-0.5f, -0.5f), new(0.5f, -0.5f), new(-0.5f, 0.5f)];
            var scaled = fraction * 3;
            var side = Math.Min(2, (int)MathF.Floor(scaled));
            return Vector2.Lerp(points[side], points[(side + 1) % 3], scaled - side);
        }

        private static PathPoints BuildPath(WorldPrimitiveParameters parameters)
        {
            var begin = Math.Clamp(parameters.PathBegin * CutQuantum, 0, 1);
            var end = Math.Clamp(1 - parameters.PathEnd * CutQuantum, begin + 0.001f, 1);
            var pathType = (byte)(parameters.PathCurve & PathMask);
            var revolutions = 1 + parameters.PathRevolutions * 0.015f;
            var baseSegments = pathType == PathLine ? 8 : Math.Max(12, (int)MathF.Ceiling(24 * revolutions));
            var segmentCount = Math.Max(1, (int)MathF.Ceiling(baseSegments * (end - begin)));
            var isClosed = pathType != PathLine
                && begin <= 0.0001f
                && end >= 0.9999f
                && Math.Abs(parameters.PathSkew) <= 1
                && parameters.PathRadiusOffset == 0
                && parameters.PathTaperX == 0
                && parameters.PathTaperY == 0;
            var points = new PathPoints(segmentCount + 1, isClosed);
            for (var index = 0; index <= segmentCount; index++)
            {
                var normalized = index / (float)segmentCount;
                var t = Lerp(begin, end, normalized);
                points.Add(CreatePathPoint(parameters, pathType, revolutions, t, normalized));
            }

            return points;
        }

        private static PathPoint CreatePathPoint(
            WorldPrimitiveParameters parameters,
            byte pathType,
            float revolutions,
            float t,
            float normalized)
        {
            var shearX = unchecked((sbyte)parameters.PathShearX) * 0.01f;
            var shearY = unchecked((sbyte)parameters.PathShearY) * 0.01f;
            var twistBegin = parameters.PathTwistBegin * 0.01f * MathF.PI;
            var twistEnd = parameters.PathTwist * 0.01f * MathF.PI;
            var twist = Lerp(twistBegin, twistEnd, normalized);
            var scaleX = PathScale(parameters.PathScaleX, parameters.PathTaperX, normalized);
            var scaleY = PathScale(parameters.PathScaleY, parameters.PathTaperY, normalized);
            if (pathType == PathLine)
            {
                var lineCenter = new Vector3(shearX * t, shearY * t, t - 0.5f);
                var lineAxisU = new Vector3(MathF.Cos(twist), MathF.Sin(twist), 0);
                var lineAxisV = new Vector3(-MathF.Sin(twist), MathF.Cos(twist), 0);
                return new PathPoint(lineCenter, lineAxisU, lineAxisV, scaleX, scaleY);
            }

            var angle = MathF.Tau * revolutions * t;
            var sine = MathF.Sin(angle);
            var cosine = MathF.Cos(angle);
            var radiusOffset = parameters.PathRadiusOffset * 0.01f;
            var radius = 0.5f * (1 + radiusOffset * (normalized * 2 - 1));
            var skew = parameters.PathSkew * 0.01f;
            var centerX = shearX * sine + Lerp(-skew, skew, normalized) * 0.5f;
            if (pathType == PathCircle2)
            {
                centerX += (indexParity(normalized) == 0 ? -0.5f : 0.5f);
            }

            var center = new Vector3(centerX, cosine * radius + shearY * sine, sine * radius);
            var tangent = Vector3.Normalize(new Vector3(0, -sine, cosine));
            var radial = Vector3.Normalize(new Vector3(0, cosine, sine));
            var axisU = RotateAroundAxis(Vector3.UnitX, tangent, twist);
            var axisV = RotateAroundAxis(radial, tangent, twist);
            return new PathPoint(center, axisU, axisV, scaleX, scaleY);

            static int indexParity(float value)
            {
                return (int)MathF.Floor(value * 16) & 1;
            }
        }

        private static float PathScale(byte encodedScale, sbyte encodedTaper, float t)
        {
            var endScale = Math.Clamp((200 - encodedScale) * 0.01f, 0, 2);
            var scale = Lerp(1, endScale, t);
            var taper = encodedTaper * 0.01f;
            var taperScale = taper >= 0 ? 1 - taper * t : 1 + taper * (1 - t);
            return Math.Max(0.001f, scale * taperScale);
        }

        private static float Lerp(float start, float end, float amount)
        {
            return start + (end - start) * amount;
        }

        private static Vector3 RotateAroundAxis(Vector3 value, Vector3 axis, float angle)
        {
            return Vector3.Transform(value, Quaternion.CreateFromAxisAngle(axis, angle));
        }

        private static Vector3 TransformProfilePoint(PathPoint pathPoint, Vector2 profilePoint)
        {
            return pathPoint.Center
                + pathPoint.AxisU * (profilePoint.X * pathPoint.ScaleX)
                + pathPoint.AxisV * (profilePoint.Y * pathPoint.ScaleY);
        }

        private static void AddPathCap(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3[,] outer,
            Vector3[,]? inner,
            PathPoints path,
            bool start,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            FlexibleContext? flexible)
        {
            var pathIndex = start == true ? 0 : path.Count - 1;
            if (inner is null)
            {
                var center = path[pathIndex].Center;
                for (var profileIndex = 0; profileIndex < outer.GetLength(1) - 1; profileIndex++)
                {
                    if (start == true)
                    {
                        AddTriangle(vertices, indices, center, outer[pathIndex, profileIndex + 1], outer[pathIndex, profileIndex], transform, color, materialSlot, flexible);
                    }
                    else
                    {
                        AddTriangle(vertices, indices, center, outer[pathIndex, profileIndex], outer[pathIndex, profileIndex + 1], transform, color, materialSlot, flexible);
                    }
                }

                return;
            }

            for (var profileIndex = 0; profileIndex < outer.GetLength(1) - 1; profileIndex++)
            {
                if (start == true)
                {
                    AddQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex + 1],
                        outer[pathIndex, profileIndex],
                        inner[pathIndex, profileIndex],
                        inner[pathIndex, profileIndex + 1],
                        transform,
                        color,
                        materialSlot,
                        flexible);
                }
                else
                {
                    AddQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex],
                        outer[pathIndex, profileIndex + 1],
                        inner[pathIndex, profileIndex + 1],
                        inner[pathIndex, profileIndex],
                        transform,
                        color,
                        materialSlot,
                        flexible);
                }
            }
        }

        private static void AddProfileCut(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3[,] outer,
            Vector3[,]? inner,
            PathPoints path,
            int profileIndex,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            FlexibleContext? flexible)
        {
            for (var pathIndex = 0; pathIndex < path.Count - 1; pathIndex++)
            {
                var firstInner = inner is null ? path[pathIndex].Center : inner[pathIndex, profileIndex];
                var secondInner = inner is null ? path[pathIndex + 1].Center : inner[pathIndex + 1, profileIndex];
                AddQuad(
                    vertices,
                    indices,
                    outer[pathIndex, profileIndex],
                    firstInner,
                    secondInner,
                    outer[pathIndex + 1, profileIndex],
                    transform,
                    color,
                    materialSlot,
                    flexible);
            }
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            FlexibleContext? flexible)
        {
            var transformedA = Vector3.Transform(FlexiblePoint(a, flexible), transform);
            var transformedB = Vector3.Transform(FlexiblePoint(b, flexible), transform);
            var transformedC = Vector3.Transform(FlexiblePoint(c, flexible), transform);
            var transformedD = Vector3.Transform(FlexiblePoint(d, flexible), transform);
            var normal = SafeNormal(transformedA, transformedB, transformedC);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, new Vector2(0, 0), color, materialSlot);
            AddVertex(vertices, transformedB, normal, new Vector2(1, 0), color, materialSlot);
            AddVertex(vertices, transformedC, normal, new Vector2(1, 1), color, materialSlot);
            AddVertex(vertices, transformedD, normal, new Vector2(0, 1), color, materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddTriangle(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            FlexibleContext? flexible)
        {
            var transformedA = Vector3.Transform(FlexiblePoint(a, flexible), transform);
            var transformedB = Vector3.Transform(FlexiblePoint(b, flexible), transform);
            var transformedC = Vector3.Transform(FlexiblePoint(c, flexible), transform);
            var normal = SafeNormal(transformedA, transformedB, transformedC);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, new Vector2(0.5f, 0.5f), color, materialSlot);
            AddVertex(vertices, transformedB, normal, new Vector2(1, 0), color, materialSlot);
            AddVertex(vertices, transformedC, normal, new Vector2(0, 0), color, materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
        }

        private static Vector3 FlexiblePoint(Vector3 point, FlexibleContext? flexible)
        {
            if (flexible is null)
            {
                return point;
            }

            var context = flexible.Value;
            var parameters = context.Parameters;
            var height = Math.Clamp(point.Z + 0.5f, 0, 1);
            var curve = height * height;
            var gravity = Math.Clamp(parameters.Gravity, -10, 10);
            var wind = Math.Clamp(parameters.WindSensitivity, 0, 10);
            var sway = MathF.Sin((point.X + point.Y) * 1.7f + context.AnimationTime * (1.2f + wind * 0.35f)) * wind * 0.02f;
            var userForce = parameters.UserForce * 0.02f;
            return new Vector3(
                point.X + (userForce.X + sway) * curve,
                point.Y + userForce.Y * curve,
                point.Z - gravity * 0.01f * curve + userForce.Z * curve);
        }

        private static Vector3 SafeNormal(Vector3 a, Vector3 b, Vector3 c)
        {
            var cross = Vector3.Cross(b - a, c - a);
            return cross.LengthSquared() < 0.000001f ? Vector3.UnitZ : Vector3.Normalize(cross);
        }

        private static void AddVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Vector4 color,
            int materialSlot)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                textureCoordinate,
                color)
            {
                MaterialSlot = materialSlot,
            });
        }

        private readonly record struct FlexibleContext(WorldFlexibleParameters Parameters, float AnimationTime);

        private sealed class ProfilePoints(
            int capacity,
            bool isClosed,
            float begin,
            float end) : List<Vector2>(capacity)
        {
            public bool IsClosed { get; } = isClosed;

            public float FractionAt(int index)
            {
                return Lerp(begin, end, index / (float)(Capacity - 1));
            }
        }

        private sealed class PathPoints(int capacity, bool isClosed) : List<PathPoint>(capacity)
        {
            public bool IsClosed { get; } = isClosed;
        }

        private readonly record struct PathPoint(
            Vector3 Center,
            Vector3 AxisU,
            Vector3 AxisV,
            float ScaleX,
            float ScaleY);
    }
}
