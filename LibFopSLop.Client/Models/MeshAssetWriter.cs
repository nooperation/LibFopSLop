using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// Writes the mesh asset the grid stores: a binary LLSD header naming each block's place, then the blocks, each a
    /// deflated LLSD document (LLModel::writeModel and writeModelToStream, llmodel.cpp:815-1230).
    /// </summary>
    public static class MeshAssetWriter
    {
        public static byte[] Write(ModelMesh mesh)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            var header = new Dictionary<string, LlsdXml.Value>();
            var blocks = new MemoryStream();
            if (mesh.Skin is { } skin)
            {
                Append(header, blocks, "skin", WriteSkin(skin));
            }

            if (mesh.Physics.BaseHull.Count > 0 || mesh.Physics.Hulls.Count > 0)
            {
                Append(header, blocks, "physics_convex", WriteHulls(mesh.Physics));
            }

            // Finer levels last, so that a viewer reading the front of the file gets the cheap ones first.
            Append(header, blocks, "lowest_lod", WriteGeometry(mesh.Lowest, mesh.NormalizedScale, mesh.Skin));
            Append(header, blocks, "low_lod", WriteGeometry(mesh.Low, mesh.NormalizedScale, mesh.Skin));
            Append(header, blocks, "medium_lod", WriteGeometry(mesh.Medium, mesh.NormalizedScale, mesh.Skin));
            Append(header, blocks, "high_lod", WriteGeometry(mesh.High, mesh.NormalizedScale, mesh.Skin));
            if (mesh.Physics.Triangles is { } triangles && mesh.Physics.Hulls.Count == 0)
            {
                Append(header, blocks, "physics_mesh", WriteGeometry(triangles, mesh.NormalizedScale, null));
            }

            return [.. LlsdBinary.Write(new LlsdXml.Map(header), includeHeader: false), .. blocks.ToArray()];
        }

        private static void Append(Dictionary<string, LlsdXml.Value> header, MemoryStream blocks, string name, LlsdXml.Value content)
        {
            var offset = checked((int)blocks.Length);
            using (var zlib = new ZLibStream(blocks, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                zlib.Write(LlsdBinary.Write(content, includeHeader: false));
            }

            header[name] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(offset),
                ["size"] = new LlsdXml.Scalar<int>(checked((int)blocks.Length) - offset),
            });
        }

        private static LlsdXml.Array WriteGeometry(ModelGeometry geometry, Vector3 normalizedScale, ModelSkin? skin)
        {
            // One position range for the whole level, so faces that meet stay closed.
            var (minimum, maximum) = geometry.Bounds();
            var faces = new List<LlsdXml.Value>(geometry.Faces.Count);
            foreach (var face in geometry.Faces)
            {
                faces.Add(face.Positions.Length < 3 || face.Indices.Length < 3
                    ? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { ["NoGeometry"] = new LlsdXml.Scalar<bool>(true) })
                    : WriteFace(face, minimum, maximum, normalizedScale, skin));
            }

            return new LlsdXml.Array(faces);
        }

        private static LlsdXml.Map WriteFace(ModelFace face, Vector3 minimum, Vector3 maximum, Vector3 normalizedScale, ModelSkin? skin)
        {
            var count = face.Positions.Length;
            if (count > ModelFace.MaximumVertices)
            {
                throw new ArgumentException($"A mesh face holds at most {ModelFace.MaximumVertices} vertices.", nameof(face));
            }

            if (face.Normals.Length != count || face.TextureCoordinates.Length != count)
            {
                throw new ArgumentException("A mesh face needs a normal and a texture coordinate for every vertex.", nameof(face));
            }

            var positions = new byte[count * 6];
            var normals = new byte[count * 6];
            var coordinates = new byte[count * 4];
            var indices = new byte[face.Indices.Length * 2];
            var minimumCoordinate = new Vector2(float.PositiveInfinity);
            var maximumCoordinate = new Vector2(float.NegativeInfinity);
            foreach (var coordinate in face.TextureCoordinates)
            {
                minimumCoordinate = Vector2.Min(minimumCoordinate, coordinate);
                maximumCoordinate = Vector2.Max(maximumCoordinate, coordinate);
            }

            for (var index = 0; index < count; index++)
            {
                WritePoint(positions.AsSpan(index * 6), face.Positions[index], minimum, maximum);
                WritePoint(normals.AsSpan(index * 6), face.Normals[index], -Vector3.One, Vector3.One);
                var coordinate = face.TextureCoordinates[index];
                WriteUnit(coordinates.AsSpan(index * 4), coordinate.X, minimumCoordinate.X, maximumCoordinate.X);
                WriteUnit(coordinates.AsSpan((index * 4) + 2), coordinate.Y, minimumCoordinate.Y, maximumCoordinate.Y);
            }

            for (var index = 0; index < face.Indices.Length; index++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(indices.AsSpan(index * 2), checked((ushort)face.Indices[index]));
            }

            var result = new Dictionary<string, LlsdXml.Value>
            {
                ["PositionDomain"] = Domain(Reals(minimum), Reals(maximum)),
                ["NormalizedScale"] = Reals(normalizedScale),
                ["Position"] = Binary(positions),
                ["Normal"] = Binary(normals),
                ["TexCoord0Domain"] = Domain(Reals(minimumCoordinate.X, minimumCoordinate.Y), Reals(maximumCoordinate.X, maximumCoordinate.Y)),
                ["TexCoord0"] = Binary(coordinates),
                ["TriangleList"] = Binary(indices),
            };
            if (skin is not null)
            {
                result["Weights"] = Binary(WriteWeights(face, skin));
            }

            return new LlsdXml.Map(result);
        }

        /// <summary>Up to four times a joint's number and its share in 16 bits; fewer than four end with 0xFF (llmodel.cpp:1030-1086).</summary>
        private static byte[] WriteWeights(ModelFace face, ModelSkin skin)
        {
            if (face.Weights is null || face.Weights.Length != face.Positions.Length)
            {
                throw new ArgumentException("A rigged face needs joints for every vertex.", nameof(face));
            }

            var result = new List<byte>(face.Weights.Length * 7);
            foreach (var weights in face.Weights)
            {
                var count = 0;
                for (var index = 0; index < ModelWeights.Maximum; index++)
                {
                    var (joint, share) = weights[index];
                    var stored = (ushort)MathF.Round(Math.Clamp(share, 0, 1) * ushort.MaxValue);
                    if (stored == 0)
                    {
                        continue;
                    }

                    if (joint < 0 || joint >= skin.Joints.Count)
                    {
                        throw new ArgumentException("A vertex names a joint the mesh does not have.", nameof(face));
                    }

                    result.Add((byte)joint);
                    result.Add((byte)stored);
                    result.Add((byte)(stored >> 8));
                    count++;
                }

                if (count < ModelWeights.Maximum)
                {
                    result.Add(0xFF);
                }
            }

            return [.. result];
        }

        /// <summary>LLMeshSkinInfo::asLLSD (llmodel.cpp:1721-1788).</summary>
        private static LlsdXml.Map WriteSkin(ModelSkin skin)
        {
            if (skin.Joints.Count is 0 or > ModelSkin.MaximumJoints)
            {
                throw new ArgumentException($"A rigged mesh has 1 to {ModelSkin.MaximumJoints} joints.", nameof(skin));
            }

            var result = new Dictionary<string, LlsdXml.Value>
            {
                ["joint_names"] = new LlsdXml.Array(skin.Joints.Select(static joint => (LlsdXml.Value)new LlsdXml.Scalar<string>(joint.Name)).ToArray()),
                ["inverse_bind_matrix"] = new LlsdXml.Array(skin.Joints.Select(static joint => (LlsdXml.Value)Matrix(joint.InverseBind)).ToArray()),
                ["bind_shape_matrix"] = Matrix(skin.BindShape),
            };
            if (skin.JointPositions)
            {
                result["alt_inverse_bind_matrix"] = new LlsdXml.Array(skin.Joints
                    .Select(static joint => (LlsdXml.Value)Matrix(joint.InverseBind with { Translation = joint.Position })).ToArray());
                result["pelvis_offset"] = new LlsdXml.Scalar<double>(0);
                if (skin.LockScale)
                {
                    result["lock_scale_if_joint_position"] = new LlsdXml.Scalar<bool>(true);
                }
            }

            return new LlsdXml.Map(result);
        }

        private static LlsdXml.Array Matrix(Matrix4x4 value)
        {
            return Reals(value.M11, value.M12, value.M13, value.M14, value.M21, value.M22, value.M23, value.M24,
                value.M31, value.M32, value.M33, value.M34, value.M41, value.M42, value.M43, value.M44);
        }

        /// <summary>LLModel::Decomposition::asLLSD (llmodel.cpp).</summary>
        private static LlsdXml.Map WriteHulls(ModelPhysics physics)
        {
            var points = physics.Hulls.SelectMany(static hull => hull).ToArray();
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            foreach (var point in points.Concat(physics.BaseHull))
            {
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
            }

            var result = new Dictionary<string, LlsdXml.Value>
            {
                ["Min"] = Reals(minimum),
                ["Max"] = Reals(maximum),
            };
            if (points.Length > 0)
            {
                // A count of 256 is stored as 0.
                result["HullList"] = Binary([.. physics.Hulls.Select(static hull => hull.Count is > 0 and <= 256
                    ? unchecked((byte)hull.Count)
                    : throw new ArgumentException("A physics hull holds 1 to 256 points."))]);
                result["Positions"] = Binary(WritePoints(points, minimum, maximum));
            }

            if (physics.BaseHull.Count > 0)
            {
                result["BoundingVerts"] = Binary(WritePoints(physics.BaseHull, minimum, maximum));
            }

            return new LlsdXml.Map(result);
        }

        private static byte[] WritePoints(IReadOnlyList<Vector3> points, Vector3 minimum, Vector3 maximum)
        {
            var bytes = new byte[points.Count * 6];
            for (var index = 0; index < points.Count; index++)
            {
                WritePoint(bytes.AsSpan(index * 6), points[index], minimum, maximum);
            }

            return bytes;
        }

        private static void WritePoint(Span<byte> target, Vector3 value, Vector3 minimum, Vector3 maximum)
        {
            WriteUnit(target, value.X, minimum.X, maximum.X);
            WriteUnit(target[2..], value.Y, minimum.Y, maximum.Y);
            WriteUnit(target[4..], value.Z, minimum.Z, maximum.Z);
        }

        private static void WriteUnit(Span<byte> target, float value, float minimum, float maximum)
        {
            // A flat axis has no range; every reader then returns the minimum.
            var unit = maximum > minimum ? (value - minimum) / (maximum - minimum) : 0f;
            BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)MathF.Round(Math.Clamp(unit, 0f, 1f) * ushort.MaxValue));
        }

        private static LlsdXml.Map Domain(LlsdXml.Array minimum, LlsdXml.Array maximum)
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { ["Min"] = minimum, ["Max"] = maximum });
        }

        internal static LlsdXml.Array Reals(Vector3 value)
        {
            return Reals(value.X, value.Y, value.Z);
        }

        internal static LlsdXml.Array Reals(params ReadOnlySpan<double> values)
        {
            var items = new LlsdXml.Value[values.Length];
            for (var index = 0; index < items.Length; index++)
            {
                items[index] = new LlsdXml.Scalar<double>(values[index]);
            }

            return new LlsdXml.Array(items);
        }

        internal static LlsdXml.Scalar<ReadOnlyMemory<byte>> Binary(byte[] bytes)
        {
            return new LlsdXml.Scalar<ReadOnlyMemory<byte>>(bytes);
        }
    }
}
