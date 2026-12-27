using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What an ID belongs to: people, groups, places, experiences, objects around, the inventory, and assets by asking for the first bytes as each type.</summary>
    public sealed partial class MainViewModel
    {
        private const byte AvatarPcode = 47;
        private const int MostUsersOfAsset = 20;
        private const int FirstAssetBytes = 64;

        // A name comes within a second; for the ID of no one the simulator says nothing at all
        private static readonly TimeSpan s_nameAnswer = TimeSpan.FromSeconds(5);

        private static readonly (ViewerAssetType Type, string Kind, FoundIdAction Action)[] s_assetKinds =
        [
            (ViewerAssetType.Texture, "Texture", FoundIdAction.View),
            (ViewerAssetType.Sound, "Sound", FoundIdAction.Play),
            (ViewerAssetType.Animation, "Animation", FoundIdAction.None),
            (ViewerAssetType.Mesh, "Mesh", FoundIdAction.None),
            (ViewerAssetType.Material, "Material", FoundIdAction.None),
            (ViewerAssetType.Settings, "Environment settings", FoundIdAction.None),
            (ViewerAssetType.Landmark, "Landmark", FoundIdAction.None),
            (ViewerAssetType.Gesture, "Gesture", FoundIdAction.None),
            (ViewerAssetType.Clothing, "Clothing", FoundIdAction.None),
            (ViewerAssetType.BodyPart, "Body part", FoundIdAction.None),
        ];

        /// <summary>Reports everything the ID belongs to, what is at hand first. Ends when the grid has answered or stayed silent.</summary>
        public async Task LookUpIdAsync(Guid id, Action<FoundId> found, CancellationToken token)
        {
            if (Client is not { } client || id == Guid.Empty)
            {
                return;
            }

            var answers = new List<string>();
            var refusals = new List<string>();
            FindIdInInventory(client, id, found);
            var questions = new List<Task>
            {
                FindIdAroundAsync(client, id, found, token),
                AskAsync(async () => await client.Names.ResolveAgentNameAsync(id, token).WaitAsync(s_nameAnswer, token).ConfigureAwait(true) is { FullName: { Length: > 0 } name } && IsRealName(name)
                    ? new FoundId("Resident", RlvNameFor(id, name), RlvHidesName(id) ? FoundIdAction.None : FoundIdAction.Profile, id)
                    : null),
                AskAsync(async () => await client.Names.ResolveGroupNameAsync(id, token).WaitAsync(s_nameAnswer, token).ConfigureAwait(true) is { Name: { Length: > 0 } name } && IsRealName(name)
                    ? new FoundId("Group", name, FoundIdAction.Group, id)
                    : null),
                AskAsync(async () => FoundId.OfPlace(id, await client.Parcels.RequestParcelInfoAsync(id, token).WaitAsync(s_nameAnswer, token).ConfigureAwait(true))),
                AskAsync(async () => await client.Experiences.GetAsync(id, token).ConfigureAwait(true) is { Name: { Length: > 0 } name }
                    ? new FoundId("Experience", name, FoundIdAction.Experience, id)
                    : null),
            };
            foreach (var (type, kind, action) in s_assetKinds)
            {
                questions.Add(AskAsync(async () =>
                {
                    await client.Inventory.GetAssetRangeAsync(id, type, 0, FirstAssetBytes, token).ConfigureAwait(true);
                    return new FoundId(kind, string.Empty, action, id);
                }));
            }

            await Task.WhenAll(questions).ConfigureAwait(true);
            DiagnosticsHub.Record("id-lookup", "ID looked up.", new { id, answers, unanswered = refusals.GroupBy(static refusal => refusal).ToDictionary(static group => group.Key, static group => group.Count()) });

            async Task AskAsync(Func<Task<FoundId?>> question)
            {
                try
                {
                    if (await question().ConfigureAwait(true) is { } answer && token.IsCancellationRequested == false)
                    {
                        answers.Add(answer.ToString());
                        found(answer);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    // Nothing of this kind has the ID, which the grid says with an error or by saying nothing
                    refusals.Add(exception.GetType().Name);
                }
            }
        }

        /// <summary>The simulator answers with a name of this sort for an ID nobody has.</summary>
        private static bool IsRealName(string name) => name.Contains("???", StringComparison.Ordinal) == false && name.Equals("unknown", StringComparison.OrdinalIgnoreCase) == false;

        private void FindIdInInventory(SecondLifeClient client, Guid id, Action<FoundId> found)
        {
            if (RlvAllowsInventory == false)
            {
                return;
            }

            if (client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.Id == id) is { } folder)
            {
                found(new FoundId("Folder in your inventory", folder.Name, FoundIdAction.ShowFolder, id));
            }

            foreach (var item in InventoryCache.FindItems(InventorySource.Personal, item => item.Id == id || item.AssetId == id))
            {
                var kind = InventoryText.AssetKind(item.AssetType, item.InventoryType);
                found(new FoundId(item.Id == id ? $"{kind} in your inventory" : $"{kind} in your inventory made with it", item.Name, FoundIdAction.ShowItem, item.Id));
            }
        }

        /// <summary>The object with the ID, or the objects around that use the texture, sound or shape with it. Their names are asked for.</summary>
        private async Task FindIdAroundAsync(SecondLifeClient client, Guid id, Action<FoundId> found, CancellationToken token)
        {
            // An ID in a texture entry is its sixteen bytes in the order they are written in
            var bytes = id.ToByteArray(bigEndian: true);
            var observed = client.Objects.GetObserved();
            var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>(observed.Count);
            foreach (var item in observed)
            {
                byLocalId[(item.RegionHandle, item.LocalId)] = item;
            }

            var self = client.Avatar.Location;
            var roots = new HashSet<Guid>();
            var reports = new List<Task>();
            foreach (var item in observed)
            {
                if (item.Pcode == AvatarPcode || (item.Id != id && (roots.Count >= MostUsersOfAsset || Uses(item) == false)))
                {
                    continue;
                }

                // Parts and worn objects have their place in what they belong to
                var root = item;
                var isWorn = false;
                while (root.ParentLocalId != 0 && byLocalId.TryGetValue((root.RegionHandle, root.ParentLocalId), out var parent))
                {
                    if (parent.Pcode == AvatarPcode)
                    {
                        isWorn = item.AttachmentState is > 0 || root.AttachmentState is > 0;
                        root = isWorn ? root with { Position = parent.Position } : root;
                        break;
                    }

                    root = parent;
                }

                if (item.Id == id || roots.Add(root.Id))
                {
                    reports.Add(ReportAsync(item, root, isWorn));
                }
            }

            await Task.WhenAll(reports).ConfigureAwait(true);

            bool Uses(WorldObjectSnapshot item)
            {
                return item.AttachedSoundId == id
                    || (item.TextureEntry is { } entry && entry.AsSpan().IndexOf(bytes) >= 0)
                    || (RenderScene.TryGetObject(item.Id, out var shown) && shown?.GeometryAssetId == id);
            }

            async Task ReportAsync(WorldObjectSnapshot item, WorldObjectSnapshot root, bool isWorn)
            {
                var named = item.Id == id ? item : root;
                var name = named.Properties?.Name ?? string.Empty;
                try
                {
                    if (name.Length == 0)
                    {
                        name = (await client.Objects.GetPropertiesFamilyAsync(named.Id, token).WaitAsync(s_nameAnswer, token).ConfigureAwait(true)).Name;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    // Shown without its name
                }

                if (token.IsCancellationRequested)
                {
                    return;
                }

                name = name.Length == 0 ? "without a name" : name;
                if (root.Position is not { } position)
                {
                    found(new FoundId("Object here", name, FoundIdAction.Details, named.Id));
                    return;
                }

                var where = self is not null && root.RegionHandle == self.RegionHandle ? $", {Vector3.Distance(self.Position, position):0} m away" : string.Empty;
                if (item.Id == id)
                {
                    found(new FoundId(isWorn ? "Worn object" : root.Id == id ? "Object here" : "Part of an object here", name + where, FoundIdAction.Details, id));
                }

                found(new FoundId(item.Id == id ? "Where it is" : isWorn ? "Used by something worn" : "Used by an object here", name + where, FoundIdAction.LookAt, root.Id) { Position = position });
            }
        }
    }
}
