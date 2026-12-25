using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Puts copies of an object where the user clicks: the create tool's "Copy Selection" (LLToolPlacer::addDuplicate,
    /// lltoolplacer.cpp:445-500). A right-click selects what it hits here, so the object to copy is remembered first.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private Guid[] _copySource = [];
        private string _copySourceName = string.Empty;

        /// <summary>Remembers whole objects for <see cref="PlaceCopiesAsync"/>. Returns what to tell the user.</summary>
        public string RememberForCopies(IReadOnlyList<Guid> rootIds, string name)
        {
            _copySource = [.. rootIds];
            _copySourceName = rootIds.Count > 1 ? $"{rootIds.Count} objects" : string.IsNullOrWhiteSpace(name) ? "the object" : name.Trim();
            DiagnosticsHub.Record("object-copies", "Object remembered for copies.", new { roots = _copySource, name = _copySourceName });
            return $"Remembered {_copySourceName}. Right-click the ground or an object and choose Build to put copies there.";
        }

        /// <summary>What <see cref="PlaceCopiesAsync"/> would copy; null when nothing is remembered or it is no longer in this region.</summary>
        public string? CopySourceName => PresentCopySource() is null ? null : _copySourceName;

        /// <summary>
        /// Puts a copy at a clicked point. On the ground that is the point itself, because the region cannot look for it
        /// there; on an object the region finds the surface with the ray from the camera.
        /// </summary>
        public async Task<string> PlaceCopiesAsync(Vector3 point, Vector3? camera, Guid targetId, bool turnLikeTarget)
        {
            if (_session.Client is not { } client || PresentCopySource() is not { } roots)
            {
                return "The object to copy is no longer here.";
            }

            try
            {
                var copies = await client.Objects.DuplicateObjectsOnRayAsync(
                    roots, CopyRay(point, camera, targetId, turnLikeTarget), selectCopies: false, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-copies", "Copies placed.", new
                {
                    roots,
                    point = point.ToString(),
                    targetId,
                    turnLikeTarget,
                    copies = copies.Select(static copy => new { copy.Id, position = copy.Position?.ToString(), rotation = copy.Rotation?.ToString() }).ToArray(),
                });
                return $"Put a copy of {_copySourceName} there.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-copies", "Copies not placed.", new { roots, error = exception.Message });
                return $"No copy was made. {DescribeCopyError(exception)}";
            }
        }

        internal void TellAboutCopies(string text) => AddSystemMessage(text, ChatMessageKind.System);

        internal static ObjectDuplicateRay CopyRay(Vector3 point, Vector3? camera, Guid targetId, bool turnLikeTarget)
        {
            var start = camera is { } eye && Vector3.Distance(eye, point) > 0.05f ? eye : point + Vector3.UnitZ * 2;

            // Past the surface, so that rounding cannot end the ray in front of it (lltoolplacer.cpp:136)
            var end = targetId == Guid.Empty ? point : point + Vector3.Normalize(point - start);
            return new ObjectDuplicateRay(start, end)
            {
                BypassRaycast = targetId == Guid.Empty,
                RayTargetId = targetId,
                CopyCenters = true,
                CopyRotates = turnLikeTarget,
            };
        }

        private Guid[]? PresentCopySource()
        {
            if (_copySource.Length == 0 || _session.Client is not { } client)
            {
                return null;
            }

            var region = client.Avatar.Location?.RegionHandle ?? 0;
            var present = client.Objects.GetObserved()
                .Where(snapshot => snapshot.ParentLocalId == 0 && snapshot.RegionHandle == region)
                .Select(static snapshot => snapshot.Id)
                .ToHashSet();
            return _copySource.All(present.Contains) ? _copySource : null;
        }

        private static string DescribeCopyError(Exception exception) => exception switch
        {
            ObjectException { Code: "ObjectDuplicateTimedOut" } => "The region made no more. The land may be full, or not let you build there.",
            ObjectException { Code: "ObjectDuplicateRequiresRootObject" } => "This works with whole objects.",
            ObjectException { Code: "ObjectNotCopyable" } => "You may not copy one of the objects.",
            _ => ErrorText.Describe(exception),
        };
    }
}
