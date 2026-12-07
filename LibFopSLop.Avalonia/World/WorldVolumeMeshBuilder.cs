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
            var profileTextureRepeat = (byte)(parameters.ProfileCurve & ProfileMask) switch
            {
                0x01 => 4f,
                0x02 or 0x03 or 0x04 => 3f,
                _ => 1f,
            };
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
                    var u0 = profile.FractionAt(profileIndex) * profileTextureRepeat;
                    var u1 = profile.FractionAt(profileIndex + 1) * profileTextureRepeat;
                    var v0 = path[pathIndex].TextureT;
                    var v1 = path[pathIndex + 1].TextureT;
                    // LLVolume orders a side quad's vertices s + mNumS*t and emits (BL,TR,TL)
                    // then (BL,BR,TR). The old order pointed every outer side face inward.
                    AddSideQuad(
                        vertices,
                        indices,
                        outer[pathIndex, profileIndex],
                        outer[pathIndex, profileIndex + 1],
                        outer[pathIndex + 1, profileIndex + 1],
                        outer[pathIndex + 1, profileIndex],
                        new Vector2(u0, v0),
                        new Vector2(u1, v0),
                        new Vector2(u1, v1),
                        new Vector2(u0, v1),
                        objectTransform,
                        Vector4.One,
                        MaterialSlot(firstMaterialSlot, materialCount, profileIndex),
                        flexible,
                        inward: false);
                    if (inner is not null)
                    {
                        AddSideQuad(
                            vertices,
                            indices,
                            inner[pathIndex, profileIndex],
                            inner[pathIndex, profileIndex + 1],
                            inner[pathIndex + 1, profileIndex + 1],
                            inner[pathIndex + 1, profileIndex],
                            new Vector2(u1, v0),
                            new Vector2(u0, v0),
                            new Vector2(u0, v1),
                            new Vector2(u1, v1),
                            objectTransform,
                            Vector4.One,
                            MaterialSlot(firstMaterialSlot, materialCount, profile.Count + profileIndex),
                            flexible,
                            inward: true);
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

        public static void AddSculpt(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            WorldSculptMap sculptMap,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(sculptMap);
            var parameters = EffectiveParameters(worldObject);
            var topology = (byte)(sculptMap.SculptType & 0x3F);
            if (topology is < 1 or > 4)
            {
                return;
            }

            SculptResolution(sculptMap.Width, sculptMap.Height, 4f, out var requestedPath, out var requestedProfile);
            var profile = BuildProfile(parameters, requestedProfile);
            var path = BuildPath(parameters, requestedPath);
            if (profile.Count < 2 || path.Count < 2)
            {
                return;
            }

            var invert = (sculptMap.SculptType & 0x40) != 0;
            var mirror = (sculptMap.SculptType & 0x80) != 0;
            var reverseHorizontal = invert != mirror;
            var profileTextureRepeat = (byte)(parameters.ProfileCurve & ProfileMask) switch
            {
                0x01 => 4f,
                0x02 or 0x03 or 0x04 => 3f,
                _ => 1f,
            };
            var outer = new Vector3[path.Count, profile.Count];
            for (var pathIndex = 0; pathIndex < path.Count; pathIndex++)
            {
                var y = (uint)(pathIndex / (float)(path.Count - 1) * sculptMap.Height);
                for (var profileIndex = 0; profileIndex < profile.Count; profileIndex++)
                {
                    var reversed = reverseHorizontal ? profile.Count - profileIndex - 1 : profileIndex;
                    var x = (uint)(reversed / (float)(profile.Count - 1) * sculptMap.Width);
                    if (y == 0 && topology == 1)
                    {
                        x = (uint)(sculptMap.Width / 2);
                    }
                    if (y == sculptMap.Height)
                    {
                        y = topology == 2 ? 0 : checked((uint)(sculptMap.Height - 1));
                        if (topology == 1)
                        {
                            x = (uint)(sculptMap.Width / 2);
                        }
                    }
                    if (x == sculptMap.Width)
                    {
                        x = topology is 1 or 2 or 4 ? 0 : checked((uint)(sculptMap.Width - 1));
                    }

                    x = Math.Min(x, checked((uint)(sculptMap.Width - 1)));
                    y = Math.Min(y, checked((uint)(sculptMap.Height - 1)));
                    var offset = checked((int)((y * (uint)sculptMap.Width + x) * 4));
                    var position = new Vector3(
                        sculptMap.Rgba[offset] / 255f - 0.5f,
                        sculptMap.Rgba[offset + 1] / 255f - 0.5f,
                        sculptMap.Rgba[offset + 2] / 255f - 0.5f);
                    if (mirror == true)
                    {
                        position.X = -position.X;
                    }

                    outer[pathIndex, profileIndex] = position;
                }
            }

            AddSculptGrid(
                vertices,
                indices,
                outer,
                path,
                profile,
                objectTransform,
                firstMaterialSlot,
                materialCount,
                mirror,
                reverseHorizontal,
                profileTextureRepeat);
            var sideCount = profile.Count - 1;
            if (path.IsClosed == false)
            {
                AddPathCap(vertices, indices, outer, null, path, start: true, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount), null);
                AddPathCap(vertices, indices, outer, null, path, start: false, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount + 1), null);
            }
            if (profile.IsClosed == false)
            {
                AddProfileCut(vertices, indices, outer, null, path, profileIndex: 0, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount + 2), null);
                AddProfileCut(vertices, indices, outer, null, path, profileIndex: profile.Count - 1, objectTransform, Vector4.One, MaterialSlot(firstMaterialSlot, materialCount, sideCount + 3), null);
            }
        }

        private static void SculptResolution(
            int width,
            int height,
            float detail,
            out int sizeS,
            out int sizeT)
        {
            var sides = detail <= 1f ? 6 : detail <= 2f ? 8 : detail <= 3f ? 16 : 32;
            var maximumLod = sides * sides;
            var maximumMap = width * height / 4;
            var vertexCount = maximumMap > 0 ? Math.Min(maximumLod, maximumMap) : maximumLod;
            var ratio = width <= 0 || height <= 0 ? 1f : width / (float)height;
            sizeS = Math.Max(4, (int)MathF.Sqrt(vertexCount / ratio));
            sizeT = Math.Max(4, vertexCount / sizeS);
            sizeS = Math.Max(4, vertexCount / sizeT);
        }

        private static void AddSculptGrid(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3[,] positions,
            PathPoints path,
            ProfilePoints profile,
            Matrix4x4 objectTransform,
            int firstMaterialSlot,
            int materialCount,
            bool mirror,
            bool reverseHorizontal,
            float profileTextureRepeat)
        {
            var pathCount = positions.GetLength(0);
            var profileCount = positions.GetLength(1);
            var firstVertex = vertices.Count;
            var accumulated = new Vector3[pathCount * profileCount];
            var transformed = new Vector3[pathCount * profileCount];
            for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
            {
                var v = path[pathIndex].TextureT;
                for (var profileIndex = 0; profileIndex < profileCount; profileIndex++)
                {
                    // The viewer scales flat-profile texture coordinates by the profile's face count
                    // (4 for square, 3 for triangles); sculpted sides keep that same mapping.
                    var u = profile.FractionAt(profileIndex) * profileTextureRepeat;
                    if (reverseHorizontal == true)
                    {
                        u = profileTextureRepeat - u;
                    }

                    var world = Vector3.Transform(positions[pathIndex, profileIndex], objectTransform);
                    var index = pathIndex * profileCount + profileIndex;
                    transformed[index] = world;
                    vertices.Add(new WorldVertex(
                        SecondLifeCoordinates.ToRenderPosition(world),
                        Vector3.UnitZ,
                        new Vector2(u, v),
                        Vector4.One)
                    {
                        MaterialSlot = MaterialSlot(firstMaterialSlot, materialCount, profileIndex),
                    });
                }
            }

            for (var pathIndex = 0; pathIndex < pathCount - 1; pathIndex++)
            {
                for (var profileIndex = 0; profileIndex < profileCount - 1; profileIndex++)
                {
                    var a = pathIndex * profileCount + profileIndex;
                    var b = (pathIndex + 1) * profileCount + profileIndex;
                    var c = (pathIndex + 1) * profileCount + profileIndex + 1;
                    var d = pathIndex * profileCount + profileIndex + 1;
                    // Viewer order: (BL,TR,TL) = (a,c,b) and (BL,BR,TR) = (a,d,c).
                    AddSculptTriangle(indices, accumulated, transformed, a, c, b, firstVertex);
                    AddSculptTriangle(indices, accumulated, transformed, a, d, c, firstVertex);
                }
            }

            for (var index = 0; index < accumulated.Length; index++)
            {
                var normal = accumulated[index].LengthSquared() < 0.000001f
                    ? Vector3.UnitZ
                    : Vector3.Normalize(accumulated[index]);
                vertices[firstVertex + index] = vertices[firstVertex + index] with
                {
                    Normal = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                };
            }
        }

        private static void AddSculptTriangle(
            List<uint> indices,
            Vector3[] accumulated,
            Vector3[] positions,
            int a,
            int b,
            int c,
            int firstVertex)
        {
            // The vertex order already produces the viewer's outward winding; mirroring only
            // changes sampling and the X coordinate, never the surface orientation.
            var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            accumulated[a] += normal;
            accumulated[b] += normal;
            accumulated[c] += normal;
            indices.Add(checked((uint)(firstVertex + a)));
            indices.Add(checked((uint)(firstVertex + b)));
            indices.Add(checked((uint)(firstVertex + c)));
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
            return BuildProfile(parameters, requestedCount: null);
        }

        private static ProfilePoints BuildProfile(WorldPrimitiveParameters parameters, int? requestedCount)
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
            var pointCount = Math.Max(2, requestedCount ?? (segmentCount + 1));
            var points = new ProfilePoints(
                pointCount,
                begin <= 0.0001f && end >= 0.9999f,
                begin,
                end);
            for (var index = 0; index < pointCount; index++)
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
            // LLProfile::genNGon scales a square's corners out to radius sqrt(2)/2 so the
            // profile fills its one-metre bounding box, and starts both polygons at the
            // viewer's canonical angle. Triangles all use the same three-point profile.
            return profileType switch
            {
                0x00 => CirclePoint(fraction),
                0x01 => PolygonPoint(fraction, 4, -3f * MathF.PI / 4f, 0.70710678f),
                0x02 or 0x03 or 0x04 => PolygonPoint(fraction, 3, 0, 0.5f),
                0x05 => HalfCirclePoint(fraction),
                _ => PolygonPoint(fraction, 4, -3f * MathF.PI / 4f, 0.70710678f),
            };
        }

        private static Vector2 CirclePoint(float fraction)
        {
            var angle = fraction * MathF.Tau;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 HalfCirclePoint(float fraction)
        {
            // The viewer's half-circle profile runs from (-0.5, 0) through (0, -0.5)
            // to (0.5, 0); revolving it around its diameter produces a sphere.
            var angle = MathF.PI + fraction * MathF.PI;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.5f;
        }

        private static Vector2 PolygonPoint(float fraction, int sides, float rotation, float radius)
        {
            var scaled = fraction * sides;
            var side = Math.Min(sides - 1, (int)MathF.Floor(scaled));
            var amount = scaled - side;
            var angle0 = rotation + side * MathF.Tau / sides;
            var angle1 = rotation + (side + 1) * MathF.Tau / sides;
            var first = new Vector2(MathF.Cos(angle0), MathF.Sin(angle0)) * radius;
            var second = new Vector2(MathF.Cos(angle1), MathF.Sin(angle1)) * radius;
            return Vector2.Lerp(first, second, amount);
        }

        private static PathPoints BuildPath(WorldPrimitiveParameters parameters)
        {
            return BuildPath(parameters, requestedCount: null);
        }

        private static PathPoints BuildPath(WorldPrimitiveParameters parameters, int? requestedCount)
        {
            var begin = Math.Clamp(parameters.PathBegin * CutQuantum, 0, 1);
            var end = Math.Clamp(1 - parameters.PathEnd * CutQuantum, begin + 0.001f, 1);
            var pathType = (byte)(parameters.PathCurve & PathMask);
            var revolutions = 1 + parameters.PathRevolutions * 0.015f;
            var baseSegments = pathType == PathLine ? 8 : Math.Max(12, (int)MathF.Ceiling(24 * revolutions));
            var segmentCount = Math.Max(1, (int)MathF.Ceiling(baseSegments * (end - begin)));
            var pointCount = Math.Max(2, requestedCount ?? (segmentCount + 1));
            var isClosed = pathType != PathLine
                && begin <= 0.0001f
                && end >= 0.9999f
                && Math.Abs(parameters.PathSkew) <= 1
                && parameters.PathRadiusOffset == 0
                && parameters.PathTaperX == 0
                && parameters.PathTaperY == 0;
            var points = new PathPoints(pointCount, isClosed);
            for (var index = 0; index < pointCount; index++)
            {
                var normalized = index / (float)(pointCount - 1);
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
                return new PathPoint(lineCenter, lineAxisU, lineAxisV, scaleX, scaleY, t);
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
            return new PathPoint(center, axisU, axisV, scaleX, scaleY, t);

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
            AddQuad(
                vertices,
                indices,
                a,
                b,
                c,
                d,
                new Vector2(0, 0),
                new Vector2(1, 0),
                new Vector2(1, 1),
                new Vector2(0, 1),
                transform,
                color,
                materialSlot,
                flexible);
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector2 uvA,
            Vector2 uvB,
            Vector2 uvC,
            Vector2 uvD,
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
            AddVertex(vertices, transformedA, normal, uvA, color, materialSlot);
            AddVertex(vertices, transformedB, normal, uvB, color, materialSlot);
            AddVertex(vertices, transformedC, normal, uvC, color, materialSlot);
            AddVertex(vertices, transformedD, normal, uvD, color, materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        /// <summary>
        /// One side quad in the viewer's (s, t) order: (BL, TR, TL) then (BL, BR, TR), with the
        /// normal derived from the first triangle. Inner (hollow) faces reverse both.
        /// </summary>
        private static void AddSideQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 bottomLeft,
            Vector3 bottomRight,
            Vector3 topRight,
            Vector3 topLeft,
            Vector2 uvBottomLeft,
            Vector2 uvBottomRight,
            Vector2 uvTopRight,
            Vector2 uvTopLeft,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            FlexibleContext? flexible,
            bool inward)
        {
            var transformedA = Vector3.Transform(FlexiblePoint(bottomLeft, flexible), transform);
            var transformedB = Vector3.Transform(FlexiblePoint(bottomRight, flexible), transform);
            var transformedC = Vector3.Transform(FlexiblePoint(topRight, flexible), transform);
            var transformedD = Vector3.Transform(FlexiblePoint(topLeft, flexible), transform);
            var normal = inward == true
                ? SafeNormal(transformedA, transformedD, transformedC)
                : SafeNormal(transformedA, transformedC, transformedD);
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, uvBottomLeft, color, materialSlot);
            AddVertex(vertices, transformedB, normal, uvBottomRight, color, materialSlot);
            AddVertex(vertices, transformedC, normal, uvTopRight, color, materialSlot);
            AddVertex(vertices, transformedD, normal, uvTopLeft, color, materialSlot);
            if (inward == true)
            {
                indices.Add(first);
                indices.Add(first + 3);
                indices.Add(first + 2);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 1);
            }
            else
            {
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 3);
                indices.Add(first);
                indices.Add(first + 1);
                indices.Add(first + 2);
            }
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
            float ScaleY,
            float TextureT);
    }
}
