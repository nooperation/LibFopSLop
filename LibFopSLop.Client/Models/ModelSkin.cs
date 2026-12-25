using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// The joints that move one corner of a rigged mesh, heaviest first. Four at most, and their shares add up to one;
    /// a share of zero means the joint is not used.
    /// </summary>
    public readonly record struct ModelWeights(int First, int Second, int Third, int Fourth, Vector4 Shares)
    {
        public const int Maximum = 4;

        public bool IsEmpty => Shares.X <= 0;

        public (int Joint, float Share) this[int index] => index switch
        {
            0 => (First, Shares.X),
            1 => (Second, Shares.Y),
            2 => (Third, Shares.Z),
            3 => (Fourth, Shares.W),
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };

        /// <summary>Keeps the four heaviest and makes them add up to one (LLDAELoader::processDomModel, lldaeloader.cpp:1670-1712).</summary>
        public static ModelWeights From(IEnumerable<(int Joint, float Share)> shares)
        {
            ArgumentNullException.ThrowIfNull(shares);
            var heaviest = shares
                .Where(static share => share.Joint >= 0 && share.Share > 0 && float.IsFinite(share.Share))
                .GroupBy(static share => share.Joint, static (joint, group) => (Joint: joint, Share: group.Sum(static share => share.Share)))
                .OrderByDescending(static share => share.Share)
                .Take(Maximum)
                .ToArray();
            var total = heaviest.Sum(static share => share.Share);
            return total <= 0 ? default : new ModelWeights(Joint(0), Joint(1), Joint(2), Joint(3), new Vector4(Share(0), Share(1), Share(2), Share(3)) / total);

            int Joint(int index)
            {
                return index < heaviest.Length ? heaviest[index].Joint : 0;
            }

            float Share(int index)
            {
                return index < heaviest.Length ? heaviest[index].Share : 0;
            }
        }

        /// <summary>The same shares with joints numbered anew; what belonged to a joint numbered -1 goes to the others.</summary>
        public ModelWeights Renumber(IReadOnlyList<int> numbers)
        {
            ArgumentNullException.ThrowIfNull(numbers);
            var result = new List<(int, float)>(Maximum);
            for (var index = 0; index < Maximum; index++)
            {
                var (joint, share) = this[index];
                if (share > 0)
                {
                    result.Add((numbers[joint], share));
                }
            }

            return From(result);
        }
    }

    /// <summary>
    /// A joint of Second Life's skeleton as a file binds it. <paramref name="InverseBind"/> takes the shape, standing as an
    /// avatar does, into the joint's space; <paramref name="Position"/> is where the file has the joint, seen from its parent.
    /// </summary>
    public sealed record ImportedJoint(string Name, Matrix4x4 InverseBind, Vector3 Position);

    /// <summary>The joints a shape is bound to; <see cref="ModelFace.Weights"/> counts into them.</summary>
    public sealed record ImportedSkin(IReadOnlyList<ImportedJoint> Joints);

    /// <summary>The skin block of a mesh asset (LLMeshSkinInfo). <paramref name="BindShape"/> undoes the fitting into the unit cube.</summary>
    public sealed record ModelSkin(IReadOnlyList<ImportedJoint> Joints, Matrix4x4 BindShape)
    {
        /// <summary>LL_MAX_JOINTS_PER_MESH_OBJECT, lljoint.h:48.</summary>
        public const int MaximumJoints = 110;

        /// <summary>The wearer's joints move to where the file has them.</summary>
        public bool JointPositions { get; init; }

        /// <summary>Joints that are moved also keep their standard size, whatever the wearer's shape says.</summary>
        public bool LockScale { get; init; }
    }
}
