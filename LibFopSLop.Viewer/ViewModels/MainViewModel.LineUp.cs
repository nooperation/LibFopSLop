using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Lines up the selected objects and puts them on the build grid.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Moves the selected objects along one axis. Returns what to tell the user.</summary>
        public Task<string> LineUpObjectsAsync(IReadOnlyList<Guid> rootIds, int axis, LineUpMode mode)
        {
            return MoveRootsAsync(rootIds, "line up", (roots, all) =>
            {
                var boxes = roots.Select(root => BoxAround(root, all)).ToArray();
                var direction = new Vector3 { [axis] = 1 };
                return SelectionLineUp.Distances(boxes, axis, mode).Select((distance, index) => roots[index].Position!.Value + direction * distance).ToArray();
            });
        }

        public Task<string> SnapObjectsToGridAsync(IReadOnlyList<Guid> rootIds)
        {
            var unit = GridResolution;
            return MoveRootsAsync(rootIds, "snap", (roots, _) => roots.Select(root => SelectionLineUp.SnapToGrid(root.Position!.Value, unit)).ToArray());
        }

        public const int MostCopies = 100;

        /// <summary>The size of the selected objects together, along the axes of the region.</summary>
        public Vector3? MeasureObjects(IReadOnlyList<Guid> rootIds)
        {
            var all = _session.Client?.Objects.GetObserved() ?? [];
            var roots = all.Where(snapshot => rootIds.Contains(snapshot.Id) && snapshot.ParentLocalId == 0 && snapshot.Position is not null).ToArray();
            if (roots.Length == 0 || roots.Length != rootIds.Count)
            {
                return null;
            }

            var box = roots.Select(root => BoxAround(root, all)).Aggregate(static (first, second) => first.Union(second));
            return box.High - box.Low;
        }

        /// <summary>
        /// Makes a row of copies, each <paramref name="step"/> away from the one before it and turned by <paramref name="degrees"/>
        /// (<see cref="CopySteps"/>). Every copy is made from the originals, and the next one only when the last has arrived, so a
        /// full parcel ends the row. Returns what to tell the user.
        /// </summary>
        public async Task<string> MakeCopiesAsync(IReadOnlyList<Guid> rootIds, int count, Vector3 step, float degrees = 0, IProgress<int>? progress = null)
        {
            if (_session.Client is not { } client)
            {
                return "Sign in first.";
            }

            if (count is < 1 or > MostCopies)
            {
                return $"Enter a number of copies from 1 to {MostCopies}.";
            }

            if (step.Length() < 0.001f)
            {
                return "Enter how far apart the copies are. Without that they would all be in the same place.";
            }

            var all = client.Objects.GetObserved();
            var roots = rootIds.Select(id => all.FirstOrDefault(snapshot => snapshot.Id == id)).OfType<WorldObjectSnapshot>().ToArray();
            if (roots.Length != rootIds.Count || roots.Any(static root => root.Position is null))
            {
                return "An object of the selection is no longer here.";
            }

            // Several objects turn together, around the middle of them all; one turns around its own centre
            var middle = roots.Length == 1 ? roots[0].Position!.Value : MiddleOf(roots, all);
            var made = 0;
            try
            {
                for (; made < count; made++)
                {
                    progress?.Report(made);
                    var (offset, turn) = CopySteps.At(made + 1, step, degrees);
                    var copies = await client.Objects.DuplicateObjectsAsync(rootIds, offset, selectCopies: false, _sessionLifetime.Token).ConfigureAwait(true);
                    if (degrees != 0)
                    {
                        await client.Objects.SetTransformsAsync(TurnCopies(roots, copies, middle, offset, turn), _sessionLifetime.Token).ConfigureAwait(true);
                    }
                }

                DiagnosticsHub.Record("object-copies", "Copies made.", new { made, of = rootIds.Count, step = step.ToString(), degrees });
                return $"Made {made} cop{(made == 1 ? "y" : "ies")}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-copies", "Copies stopped.", new { made, count, error = exception.Message });
                return $"Made {made} of {count} copies. {DescribeCopyError(exception)}";
            }
        }

        private static Vector3 MiddleOf(WorldObjectSnapshot[] roots, IReadOnlyList<WorldObjectSnapshot> all)
        {
            var box = roots.Select(root => BoxAround(root, all)).Aggregate(static (first, second) => first.Union(second));
            return (box.Low + box.High) / 2;
        }

        /// <summary>The copies come in any order: each belongs to the original whose place, moved along, it is nearest to.</summary>
        internal static ObjectBatchTransform[] TurnCopies(
            IReadOnlyList<WorldObjectSnapshot> roots, IReadOnlyList<WorldObjectSnapshot> copies, Vector3 middle, Vector3 offset, Quaternion turn)
        {
            var left = copies.ToList();
            var transforms = new List<ObjectBatchTransform>(roots.Count);
            foreach (var root in roots)
            {
                var place = root.Position!.Value;
                var copy = left.MinBy(candidate => Vector3.DistanceSquared(candidate.Position ?? Vector3.Zero, place + offset))!;
                left.Remove(copy);
                transforms.Add(new ObjectBatchTransform(copy.Id, new ObjectTransform(
                    middle + offset + Vector3.Transform(place - middle, turn),
                    Quaternion.Normalize(turn * (root.Rotation ?? Quaternion.Identity)))));
            }

            return [.. transforms];
        }

        private static UprightBox BoxAround(WorldObjectSnapshot root, IReadOnlyList<WorldObjectSnapshot> all)
        {
            var position = root.Position!.Value;
            var rotation = root.Rotation ?? Quaternion.Identity;
            var box = UprightBox.Around(position, rotation, root.Scale ?? Vector3.Zero);
            foreach (var part in all)
            {
                if (part.ParentLocalId == root.LocalId && part.RegionHandle == root.RegionHandle && part.Position is { } offset)
                {
                    box = box.Union(UprightBox.Around(
                        position + Vector3.Transform(offset, rotation),
                        rotation * (part.Rotation ?? Quaternion.Identity),
                        part.Scale ?? Vector3.Zero));
                }
            }

            return box;
        }

        private async Task<string> MoveRootsAsync(
            IReadOnlyList<Guid> rootIds,
            string what,
            Func<WorldObjectSnapshot[], IReadOnlyList<WorldObjectSnapshot>, Vector3[]> target)
        {
            if (_session.Client is not { } client)
            {
                return "Sign in first.";
            }

            var all = client.Objects.GetObserved();
            var roots = rootIds.Select(id => all.FirstOrDefault(snapshot => snapshot.Id == id)).OfType<WorldObjectSnapshot>().ToArray();
            if (roots.Length == 0 || roots.Length != rootIds.Count || roots.Any(static root => root.Position is null))
            {
                return "An object of the selection is no longer here.";
            }

            if (roots.Any(static root => root.ParentLocalId != 0) || roots.Select(static root => root.RegionHandle).Distinct().Count() > 1)
            {
                return "This works with whole objects in one region.";
            }

            var positions = target(roots, all);
            var moves = roots
                .Select((root, index) => (Root: root, To: positions[index]))
                .Where(static move => Vector3.Distance(move.Root.Position!.Value, move.To) > 0.0005f)
                .Select(static move => new ObjectBatchTransform(move.Root.Id, new ObjectTransform(move.To)))
                .ToArray();
            if (moves.Length == 0)
            {
                return "Nothing had to move.";
            }

            try
            {
                await client.Objects.SetTransformsAsync(moves, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-line-up", "Objects moved.", new { what, moved = moves.Length, of = roots.Length });
                return $"Moved {moves.Length} object{(moves.Length == 1 ? string.Empty : "s")}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-line-up", "Objects not moved.", new { what, error = exception.Message });
                return $"Could not move the objects: {ErrorText.Describe(exception)}";
            }
        }
    }
}
