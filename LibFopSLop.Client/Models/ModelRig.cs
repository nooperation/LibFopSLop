using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// Turns the skeleton of a file into Second Life's. The avatar's bones are never turned at rest, while a modelling
    /// program turns them any way it likes, so a joint is bound by its place and by how far the file's rest pose is from
    /// the pose the shape was bound in (LLGLTFLoader::computeViewerBindMatrix, llgltfloader.cpp:1676).
    /// </summary>
    internal sealed class ModelRig
    {
        private static readonly string[] s_pairs = ["mShoulder", "mCollar", "mElbow", "mWrist", "mHip", "mKnee", "mAnkle"];

        private readonly int[] _map;
        private readonly int _fallback;

        private ModelRig(ImportedSkin skin, int[] map, Matrix4x4 facing)
        {
            Skin = skin;
            Facing = facing;
            _map = map;
            _fallback = Math.Max(0, skin.Joints.ToList().FindIndex(static joint => joint.Name == "mPelvis"));
        }

        public ImportedSkin Skin { get; }

        /// <summary>Turns the shape to look along +x as an avatar does. Belongs behind everything else that places the shape.</summary>
        public Matrix4x4 Facing { get; }

        /// <summary>Null when the file's joints are not those of an avatar.</summary>
        public static ModelRig? Create(IReadOnlyList<Joint> joints, ISet<string> notes)
        {
            var skeleton = ModelSkeleton.Default;
            var known = joints.Select(joint => skeleton.IndexOf(joint.Name)).ToArray();
            if (known.All(static index => index < 0))
            {
                notes.Add("The model is rigged to bones that an avatar does not have. It is imported as it stands, without them.");
                return null;
            }

            // The joints used, in the file's order, each once even when the file has it under two names.
            var used = known.Where(static index => index >= 0).Distinct().ToList();
            var map = new int[joints.Count];
            var strangers = 0;
            for (var index = 0; index < joints.Count; index++)
            {
                var from = index;
                for (var step = 0; from >= 0 && known[from] < 0 && step < joints.Count; step++)
                {
                    from = joints[from].Parent;
                }

                map[index] = from >= 0 && known[from] >= 0 ? used.IndexOf(known[from]) : -1;
                strangers += known[index] < 0 ? 1 : 0;
            }

            if (strangers > 0)
            {
                notes.Add($"{strangers:N0} of {joints.Count:N0} bones are unknown to an avatar. What they moved now moves with the nearest known bone above them.");
            }

            var facing = Face(joints, known);
            if (facing.IsIdentity == false)
            {
                notes.Add("The rigged model did not look the way avatars do and was turned.");
            }

            var sources = used.Select(bone => joints[Array.IndexOf(known, bone)]).ToArray();
            var places = new Dictionary<int, Vector3>();
            for (var index = 0; index < used.Count; index++)
            {
                places[used[index]] = Vector3.Transform(sources[index].Rest, facing);
            }

            // Files made for Second Life have its untwisted bones, and what they say is taken as it is, as LLDAELoader does.
            var bones = Enumerable.Range(0, used.Count).Where(index => skeleton[used[index]].IsVolume == false).ToArray();
            var exact = facing.IsIdentity && sources.All(static joint => joint.InverseBind is not null)
                && (bones.Length == 0 || bones.Any(index => IsUntwisted(sources[index].InverseBind!.Value)));
            Matrix4x4.Invert(facing, out var facingBack);
            var result = new ImportedJoint[used.Count];
            for (var index = 0; index < result.Length; index++)
            {
                var bone = skeleton[used[index]];
                var source = sources[index];
                var place = places[used[index]];
                var parent = bone.Parent < 0 ? Vector3.Zero : Place(bone.Parent);
                if (exact)
                {
                    // The file's own distance only fits an avatar when both hang the joint from the same one.
                    var hangsAlike = source.Parent < 0 ? bone.Parent < 0 : known[source.Parent] == bone.Parent;
                    result[index] = new ImportedJoint(bone.Name, source.InverseBind!.Value, hangsAlike && source.Local is { } local ? local : place - parent);
                    continue;
                }

                Matrix4x4.Invert(bone.At(place), out var inverse);
                result[index] = new ImportedJoint(bone.Name, facingBack * source.Pose * facing * inverse, place - parent);
            }

            return new ModelRig(new ImportedSkin(result), map, facing);

            Vector3 Place(int bone)
            {
                if (places.TryGetValue(bone, out var place) == false)
                {
                    place = skeleton[bone].Position + (skeleton[bone].Parent < 0 ? Vector3.Zero : Place(skeleton[bone].Parent));
                    places[bone] = place;
                }

                return place;
            }
        }

        /// <summary>A corner's joints in terms of <see cref="Skin"/>. One that nothing moves goes with the pelvis.</summary>
        public ModelWeights Weigh(IEnumerable<(int Joint, float Share)> shares)
        {
            var result = ModelWeights.From(shares.Select(share => (share.Joint >= 0 && share.Joint < _map.Length ? _map[share.Joint] : -1, share.Share)));
            return result.IsEmpty ? ModelWeights.From([(_fallback, 1f)]) : result;
        }

        private static Matrix4x4 Face(IReadOnlyList<Joint> joints, int[] known)
        {
            foreach (var pair in s_pairs)
            {
                var left = Array.IndexOf(known, ModelSkeleton.Default.IndexOf(pair + "Left"));
                var right = Array.IndexOf(known, ModelSkeleton.Default.IndexOf(pair + "Right"));
                if (left < 0 || right < 0)
                {
                    continue;
                }

                // An avatar looks along +x and so has its left at +y.
                var across = joints[left].Rest - joints[right].Rest;
                if (Math.Abs(across.X) + Math.Abs(across.Y) < 1e-4f)
                {
                    continue;
                }

                if (Math.Abs(across.Y) >= Math.Abs(across.X))
                {
                    return across.Y > 0 ? Matrix4x4.Identity : new Matrix4x4(-1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
                }

                return across.X > 0
                    ? new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)
                    : new Matrix4x4(0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
            }

            return Matrix4x4.Identity;
        }

        private static bool IsUntwisted(Matrix4x4 matrix)
        {
            return IsNear(matrix with { M41 = 0, M42 = 0, M43 = 0 }, Matrix4x4.Identity, 0.01f);
        }

        public static bool IsNear(Matrix4x4 first, Matrix4x4 second, float tolerance)
        {
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 4; column++)
                {
                    if (Math.Abs(first[row, column] - second[row, column]) > tolerance)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// A joint as the file has it, in metres with z up. <paramref name="Parent"/> counts into the same list or is -1.
        /// <paramref name="Rest"/> is its place at rest and <paramref name="Pose"/> what the rest pose does to a shape bound
        /// to it. <paramref name="InverseBind"/> and <paramref name="Local"/> are the file's own numbers, given when the file
        /// is in metres with z up already.
        /// </summary>
        public sealed record Joint(string Name, int Parent, Vector3 Rest, Matrix4x4 Pose, Matrix4x4? InverseBind = null, Vector3? Local = null);
    }
}
