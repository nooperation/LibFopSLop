using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public enum WorldGltfAnimationPath
    {
        Translation,
        Rotation,
        Scale,
    }

    public enum WorldGltfInterpolation
    {
        Linear,
        Step,
        CubicSpline,
    }

    /// <summary>A node's rest transform. Nodes authored with a matrix keep it unless an animation channel targets them.</summary>
    public sealed record WorldGltfNode(int Parent, Matrix4x4 RestMatrix, Vector3 Translation, Quaternion Rotation, Vector3 Scale);

    /// <summary>Keyframe times and flattened output values (three or four floats per key, tripled for cubic splines).</summary>
    public sealed record WorldGltfSampler(float[] Times, float[] Values, int Components, WorldGltfInterpolation Interpolation);

    public sealed record WorldGltfChannel(int Node, WorldGltfAnimationPath Path, int Sampler);

    public sealed record WorldGltfSkinBinding(int[] Joints, Matrix4x4[] InverseBindMatrices);

    /// <summary>
    /// The source-space vertex inputs needed to re-pose a decoded GLTF mesh. Rigid vertices follow
    /// <see cref="Nodes"/>; skinned vertices (a non-negative <see cref="Skins"/> entry) blend their skin's joints.
    /// </summary>
    public sealed record WorldGltfVertexBindings(
        Vector3[] Positions,
        Vector3[] Normals,
        int[] Nodes,
        int[] Skins,
        Vector4[] Joints,
        Vector4[] Weights);

    /// <summary>
    /// A GLTF asset's node animation (LL::GLTF::Animation). Like the viewer, only the first animation plays, it
    /// loops over the sampler time range, and it drives node translation, rotation and scale before rigid and
    /// skinned vertices are re-posed.
    /// </summary>
    public sealed class WorldGltfAnimation
    {
        private readonly WorldGltfNode[] _nodes;
        private readonly WorldGltfSampler[] _samplers;
        private readonly WorldGltfChannel[] _channels;
        private readonly WorldGltfSkinBinding[] _skins;
        private readonly WorldGltfVertexBindings _vertices;
        private readonly uint[] _indices;
        private readonly Matrix4x4 _sourceToSecondLife;

        public WorldGltfAnimation(
            IReadOnlyList<WorldGltfNode> nodes,
            IReadOnlyList<WorldGltfSampler> samplers,
            IReadOnlyList<WorldGltfChannel> channels,
            IReadOnlyList<WorldGltfSkinBinding> skins,
            WorldGltfVertexBindings vertices,
            IReadOnlyList<uint> indices,
            Matrix4x4 sourceToSecondLife)
        {
            ArgumentNullException.ThrowIfNull(nodes);
            ArgumentNullException.ThrowIfNull(samplers);
            ArgumentNullException.ThrowIfNull(channels);
            ArgumentNullException.ThrowIfNull(skins);
            ArgumentNullException.ThrowIfNull(vertices);
            ArgumentNullException.ThrowIfNull(indices);
            _nodes = nodes.ToArray();
            _samplers = samplers.ToArray();
            _channels = channels.ToArray();
            _skins = skins.ToArray();
            _vertices = vertices;
            _indices = indices.ToArray();
            _sourceToSecondLife = sourceToSecondLife;
            StartTime = _samplers.Length == 0 ? 0 : _samplers.Min(sampler => sampler.Times[0]);
            EndTime = _samplers.Length == 0 ? 0 : _samplers.Max(sampler => sampler.Times[^1]);
        }

        public float StartTime { get; }

        public float EndTime { get; }

        /// <summary>Returns the mesh with positions and normals posed at the given clock time.</summary>
        public WorldObjectMesh Pose(WorldObjectMesh mesh, float timeSeconds)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            var count = _vertices.Positions.Length;
            if (mesh.Positions.Length != count)
            {
                return mesh;
            }

            var globals = ComputeGlobalTransforms(LoopTime(timeSeconds));
            var jointMatrices = new Matrix4x4[_skins.Length][];
            for (var skin = 0; skin < _skins.Length; skin++)
            {
                var binding = _skins[skin];
                var matrices = new Matrix4x4[binding.Joints.Length];
                for (var joint = 0; joint < matrices.Length; joint++)
                {
                    matrices[joint] = binding.InverseBindMatrices[joint] * globals[binding.Joints[joint]];
                }

                jointMatrices[skin] = matrices;
            }

            var nodeTransforms = new Matrix4x4?[_nodes.Length];
            var nodeNormalTransforms = new Matrix4x4[_nodes.Length];
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var missingNormals = false;
            for (var index = 0; index < count; index++)
            {
                Matrix4x4 transform;
                Matrix4x4 normalTransform;
                var skin = _vertices.Skins[index];
                if (skin >= 0)
                {
                    transform = BlendJoints(jointMatrices[skin], _vertices.Joints[index], _vertices.Weights[index]) * _sourceToSecondLife;
                    normalTransform = InverseTranspose(transform);
                }
                else
                {
                    var node = _vertices.Nodes[index];
                    if (nodeTransforms[node] is not { } cached)
                    {
                        cached = globals[node] * _sourceToSecondLife;
                        nodeTransforms[node] = cached;
                        nodeNormalTransforms[node] = InverseTranspose(cached);
                    }

                    transform = cached;
                    normalTransform = nodeNormalTransforms[node];
                }

                positions[index] = Vector3.Transform(_vertices.Positions[index], transform);
                var normal = _vertices.Normals[index];
                if (normal == Vector3.Zero)
                {
                    missingNormals = true;
                }
                else
                {
                    normals[index] = Vector3.TransformNormal(normal, normalTransform);
                }
            }

            if (missingNormals == true)
            {
                SecondLifeAssetMeshDecoder.FillMissingNormals(positions, normals, _indices);
            }

            return mesh with { Positions = positions, Normals = normals };
        }

        /// <summary>Animation::apply: fmod(time, max - min) + min.</summary>
        private float LoopTime(float timeSeconds)
        {
            var duration = EndTime - StartTime;
            if (duration <= 0 || float.IsFinite(timeSeconds) == false)
            {
                return StartTime;
            }

            var local = timeSeconds % duration;
            if (local < 0)
            {
                local += duration;
            }

            return local + StartTime;
        }

        private Matrix4x4[] ComputeGlobalTransforms(float time)
        {
            var translations = new Vector3[_nodes.Length];
            var rotations = new Quaternion[_nodes.Length];
            var scales = new Vector3[_nodes.Length];
            var animated = new bool[_nodes.Length];
            for (var index = 0; index < _nodes.Length; index++)
            {
                translations[index] = _nodes[index].Translation;
                rotations[index] = _nodes[index].Rotation;
                scales[index] = _nodes[index].Scale;
            }

            foreach (var channel in _channels)
            {
                var sampler = _samplers[channel.Sampler];
                animated[channel.Node] = true;
                switch (channel.Path)
                {
                    case WorldGltfAnimationPath.Translation:
                        translations[channel.Node] = SampleVector(sampler, time);
                        break;
                    case WorldGltfAnimationPath.Rotation:
                        rotations[channel.Node] = SampleRotation(sampler, time);
                        break;
                    case WorldGltfAnimationPath.Scale:
                        scales[channel.Node] = SampleVector(sampler, time);
                        break;
                }
            }

            var globals = new Matrix4x4[_nodes.Length];
            var computed = new bool[_nodes.Length];
            for (var index = 0; index < _nodes.Length; index++)
            {
                Compute(index);
            }

            return globals;

            Matrix4x4 Compute(int index)
            {
                if (computed[index] == true)
                {
                    return globals[index];
                }

                var node = _nodes[index];
                var local = animated[index] == true
                    ? Matrix4x4.CreateScale(scales[index])
                        * Matrix4x4.CreateFromQuaternion(rotations[index])
                        * Matrix4x4.CreateTranslation(translations[index])
                    : node.RestMatrix;
                globals[index] = node.Parent < 0 ? local : local * Compute(node.Parent);
                computed[index] = true;
                return globals[index];
            }
        }

        private static Vector3 SampleVector(WorldGltfSampler sampler, float time)
        {
            return new Vector3(Sample(sampler, time, 0), Sample(sampler, time, 1), Sample(sampler, time, 2));
        }

        private static Quaternion SampleRotation(WorldGltfSampler sampler, float time)
        {
            if (sampler.Interpolation == WorldGltfInterpolation.Linear && sampler.Times.Length > 1)
            {
                FindFrame(sampler.Times, time, out var frame, out var t);
                var first = ReadQuaternion(sampler, frame);
                var second = ReadQuaternion(sampler, frame + 1);
                return Quaternion.Normalize(Quaternion.Slerp(first, second, t));
            }

            var rotation = new Quaternion(Sample(sampler, time, 0), Sample(sampler, time, 1), Sample(sampler, time, 2), Sample(sampler, time, 3));
            return rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        }

        private static Quaternion ReadQuaternion(WorldGltfSampler sampler, int key)
        {
            var offset = key * sampler.Components;
            return new Quaternion(sampler.Values[offset], sampler.Values[offset + 1], sampler.Values[offset + 2], sampler.Values[offset + 3]);
        }

        private static float Sample(WorldGltfSampler sampler, float time, int component)
        {
            var times = sampler.Times;
            var stride = sampler.Components;
            if (sampler.Interpolation == WorldGltfInterpolation.CubicSpline)
            {
                // Each key stores in-tangent, value and out-tangent.
                if (times.Length < 2)
                {
                    return sampler.Values[stride + component];
                }

                FindFrame(times, time, out var key, out var t);
                var delta = times[key + 1] - times[key];
                var start = sampler.Values[(key * 3 + 1) * stride + component];
                var outTangent = sampler.Values[(key * 3 + 2) * stride + component] * delta;
                var end = sampler.Values[((key + 1) * 3 + 1) * stride + component];
                var inTangent = sampler.Values[(key + 1) * 3 * stride + component] * delta;
                var t2 = t * t;
                var t3 = t2 * t;
                return (2 * t3 - 3 * t2 + 1) * start + (t3 - 2 * t2 + t) * outTangent + (-2 * t3 + 3 * t2) * end + (t3 - t2) * inTangent;
            }

            if (times.Length < 2)
            {
                return sampler.Values[component];
            }

            FindFrame(times, time, out var frame, out var amount);
            var first = sampler.Values[frame * stride + component];
            if (sampler.Interpolation == WorldGltfInterpolation.Step)
            {
                return amount >= 1 ? sampler.Values[(frame + 1) * stride + component] : first;
            }

            var second = sampler.Values[(frame + 1) * stride + component];
            return first + (second - first) * amount;
        }

        /// <summary>Sampler::getFrameInfo: clamp before the first key and after the last key.</summary>
        private static void FindFrame(float[] times, float time, out int frame, out float t)
        {
            if (time <= times[0])
            {
                frame = 0;
                t = 0;
                return;
            }

            if (time >= times[^1])
            {
                frame = times.Length - 2;
                t = 1;
                return;
            }

            var index = Array.BinarySearch(times, time);
            frame = index >= 0 ? index : ~index - 1;
            frame = Math.Clamp(frame, 0, times.Length - 2);
            var span = times[frame + 1] - times[frame];
            t = span > 0 ? Math.Clamp((time - times[frame]) / span, 0, 1) : 0;
        }

        private static Matrix4x4 BlendJoints(Matrix4x4[] joints, Vector4 indices, Vector4 weights)
        {
            var result = new Matrix4x4();
            var total = 0f;
            for (var influence = 0; influence < 4; influence++)
            {
                var weight = weights[influence];
                if (weight <= 0)
                {
                    continue;
                }

                var joint = (int)MathF.Round(indices[influence]);
                if (joint < 0 || joint >= joints.Length)
                {
                    continue;
                }

                result += joints[joint] * weight;
                total += weight;
            }

            if (total <= 0)
            {
                return Matrix4x4.Identity;
            }

            return MathF.Abs(total - 1) > 0.0001f ? Matrix4x4.Multiply(result, 1 / total) : result;
        }

        private static Matrix4x4 InverseTranspose(Matrix4x4 transform)
        {
            return Matrix4x4.Invert(transform, out var inverse) == true ? Matrix4x4.Transpose(inverse) : transform;
        }
    }
}
