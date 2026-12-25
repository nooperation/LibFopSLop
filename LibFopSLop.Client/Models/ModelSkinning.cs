using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>Keeps every level of a rigged shape bound to the same joints.</summary>
    internal static class ModelSkinning
    {
        /// <summary>
        /// Binds a level that came from its own file to the full model's joints: by name when that file is rigged too, and
        /// otherwise as the nearest corner of the full model is.
        /// </summary>
        public static ModelGeometry Bind(ModelGeometry level, ImportedSkin? own, ModelGeometry full, ImportedSkin skin)
        {
            var numbers = own?.Joints.Select(joint => Enumerable.Range(0, skin.Joints.Count).FirstOrDefault(index => skin.Joints[index].Name == joint.Name, -1)).ToArray();
            Nearest? nearest = null;
            return new ModelGeometry(level.Faces.Select(face => face with { Weights = [.. face.Positions.Select((position, index) => Find(face, position, index))] }).ToArray());

            ModelWeights Find(ModelFace face, Vector3 position, int index)
            {
                if (numbers is not null && face.Weights?[index].Renumber(numbers) is { IsEmpty: false } weights)
                {
                    return weights;
                }

                return (nearest ??= new Nearest(full)).Find(position);
            }
        }

        /// <summary>
        /// A mesh has at most <see cref="ModelSkin.MaximumJoints"/> joints. Beyond that the ones that move nothing go
        /// first, then those that move the least. The numbers say what each old joint is now; null when nothing changed.
        /// <c>Lost</c> is true when something was moved by a joint left out.
        /// </summary>
        public static (ImportedSkin Skin, int[]? Numbers, bool Lost) Limit(ImportedSkin skin, IEnumerable<ModelGeometry?> levels)
        {
            if (skin.Joints.Count <= ModelSkin.MaximumJoints)
            {
                return (skin, null, false);
            }

            var moved = new double[skin.Joints.Count];
            foreach (var weights in levels.SelectMany(static level => level?.Faces ?? []).SelectMany(static face => face.Weights ?? []))
            {
                for (var index = 0; index < ModelWeights.Maximum; index++)
                {
                    var (joint, share) = weights[index];
                    moved[joint] += share;
                }
            }

            var kept = Enumerable.Range(0, moved.Length).OrderByDescending(joint => moved[joint]).Take(ModelSkin.MaximumJoints).Order().ToArray();
            var numbers = Enumerable.Repeat(-1, moved.Length).ToArray();
            for (var index = 0; index < kept.Length; index++)
            {
                numbers[kept[index]] = index;
            }

            return (new ImportedSkin([.. kept.Select(joint => skin.Joints[joint])]), numbers, Enumerable.Range(0, moved.Length).Any(joint => numbers[joint] < 0 && moved[joint] > 0));
        }

        public static ModelGeometry Renumber(ModelGeometry geometry, int[] numbers)
        {
            return new ModelGeometry(geometry.Faces.Select(face => face with
            {
                Weights = face.Weights is null ? null : [.. face.Weights.Select(weights => weights.Renumber(numbers) is { IsEmpty: false } kept ? kept : ModelWeights.From([(0, 1f)]))],
            }).ToArray());
        }

        /// <summary>Finds the corner closest to a point among corners sorted along x.</summary>
        private sealed class Nearest
        {
            private readonly (Vector3 Position, ModelWeights Weights)[] _corners;

            public Nearest(ModelGeometry geometry)
            {
                _corners = [.. geometry.Faces
                    .SelectMany(static face => face.Positions.Zip(face.Weights ?? new ModelWeights[face.Positions.Length]))
                    .DistinctBy(static corner => corner.First)
                    .OrderBy(static corner => corner.First.X)];
            }

            public ModelWeights Find(Vector3 position)
            {
                int low = 0, high = _corners.Length;
                while (low < high)
                {
                    var middle = (low + high) / 2;
                    (low, high) = _corners[middle].Position.X < position.X ? (middle + 1, high) : (low, middle);
                }

                var best = float.PositiveInfinity;
                var result = default(ModelWeights);
                for (int before = low - 1, after = low; before >= 0 || after < _corners.Length;)
                {
                    var left = before >= 0 ? position.X - _corners[before].Position.X : float.PositiveInfinity;
                    var right = after < _corners.Length ? _corners[after].Position.X - position.X : float.PositiveInfinity;
                    var along = Math.Min(left, right);
                    if (along * along >= best)
                    {
                        break;
                    }

                    var corner = _corners[left <= right ? before-- : after++];
                    var distance = Vector3.DistanceSquared(corner.Position, position);
                    if (distance < best)
                    {
                        (best, result) = (distance, corner.Weights);
                    }
                }

                return result;
            }
        }
    }
}
