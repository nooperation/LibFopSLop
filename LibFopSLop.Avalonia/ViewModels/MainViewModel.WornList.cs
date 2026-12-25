using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One worn object of a resident, with who made it.</summary>
    public sealed record WornObjectRow(Guid ObjectId, string Place, string Name, Guid CreatorId, string CreatorName, int PartCount)
    {
        public string PartText => PartCount == 1 ? "1 part" : $"{PartCount} parts";

        public override string ToString() => $"{Name}, on {Place}, made by {(CreatorName.Length == 0 ? "someone unknown" : CreatorName)}, {PartText}";
    }

    /// <summary>What a resident in view wears: the object details (<see cref="LoadObjectInspectRowsAsync"/>) of their attachments, one row each.</summary>
    public sealed partial class MainViewModel
    {
        public event EventHandler<(Guid AgentId, string Name)>? WornListRequested;

        public void RequestWornList(Guid agentId, string name) => WornListRequested?.Invoke(this, (agentId, name));

        /// <summary>Null when the resident is not in view. The simulator sends no HUDs of others, so there are none.</summary>
        public async Task<IReadOnlyList<WornObjectRow>?> LoadWornListAsync(Guid agentId)
        {
            if (RenderScene.CaptureAttachmentTrees(agentId) is not { } capture)
            {
                return null;
            }

            var trees = capture.Trees.Where(static tree => WorldHudLayout.IsHudPoint(tree.Root.AttachmentPoint) == false).ToArray();
            var details = (await LoadObjectInspectRowsAsync([.. trees.Select(static tree => tree.Root.Id)], wholeLinksets: false).ConfigureAwait(true))
                .ToDictionary(static row => row.ObjectId);
            var rows = trees
                .Select(tree =>
                {
                    var point = (AttachmentPoint)tree.Root.AttachmentPoint;
                    var row = details.GetValueOrDefault(tree.Root.Id);
                    return new WornObjectRow(
                        tree.Root.Id,
                        AttachmentPoints.Find(point)?.Name ?? InventoryText.AttachmentPointName(point),
                        row?.Name ?? "(unknown)",
                        row?.CreatorId ?? Guid.Empty,
                        row?.CreatorName ?? string.Empty,
                        tree.Parts.Count);
                })
                .OrderBy(static row => row.Place, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            DiagnosticsHub.Record("worn-list", "Read what a resident wears.", new { agentId, count = rows.Length, unnamed = rows.Count(static row => row.CreatorId == Guid.Empty) });
            return rows;
        }
    }
}
