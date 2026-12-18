using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The asset types the bulk permission floater offers, in its checkbox order.</summary>
    public static class BulkPermissionTypes
    {
        public static readonly (string Label, int AssetType)[] All =
        [
            ("Animations", 20),
            ("Body parts", 13),
            ("Clothing", 5),
            ("Gestures", 21),
            ("Notecards", 7),
            ("Objects", 6),
            ("Scripts", 10),
            ("Sounds", 1),
            ("Textures", 0),
            ("Environment settings", 56),
            ("Materials", 57),
        ];

        public static int[] AssetTypes(int mask) =>
            All.Where((_, index) => (mask & (1 << index)) != 0).Select(entry => entry.AssetType).ToArray();
    }

    /// <summary>Masks for one bulk permission run (LLFloaterPerms::getNextOwnerPerms/getEveryonePerms/getGroupPerms).</summary>
    public sealed record BulkPermissionOptions(int TypeMask, bool ShareWithGroup, bool EveryoneCopy, bool NextOwnerModify, bool NextOwnerCopy, bool NextOwnerTransfer)
    {
        private const uint Transfer = 1u << 13;
        private const uint Modify = 1u << 14;
        private const uint Copy = 1u << 15;
        private const uint Move = 1u << 19;

        public uint NextOwnerMask => Move | (NextOwnerCopy ? Copy : 0) | (NextOwnerModify ? Modify : 0) | (NextOwnerTransfer ? Transfer : 0);

        public uint EveryoneMask => EveryoneCopy ? Copy : 0;

        public uint GroupMask => ShareWithGroup ? Copy | Move | Modify : 0;
    }

    public sealed record BulkPermissionOutcome(int Objects, int Matched, int Sent, int Confirmed, int Unchanged, int Skipped, int Failed);

    public sealed partial class MainViewModel
    {
        public BulkPermissionOptions BulkPermissionSettings
        {
            get => new(_settings.BulkChangeTypes, _settings.BulkChangeShareWithGroup, _settings.BulkChangeEveryoneCopy,
                _settings.BulkChangeNextOwnerModify, _settings.BulkChangeNextOwnerCopy, _settings.BulkChangeNextOwnerTransfer);
            set
            {
                _settings.BulkChangeTypes = value.TypeMask;
                _settings.BulkChangeShareWithGroup = value.ShareWithGroup;
                _settings.BulkChangeEveryoneCopy = value.EveryoneCopy;
                _settings.BulkChangeNextOwnerModify = value.NextOwnerModify;
                _settings.BulkChangeNextOwnerCopy = value.NextOwnerCopy;
                _settings.BulkChangeNextOwnerTransfer = value.NextOwnerTransfer;
                _settings.Save();
            }
        }

        /// <summary>
        /// LLFloaterBulkPermission::doApply: every modifiable part of the selected linksets, one object at a time; for
        /// each, the matching task-inventory items get the new next-owner/everyone/group masks.
        /// </summary>
        public async Task<BulkPermissionOutcome> ApplyBulkPermissionsAsync(IReadOnlyList<Guid> rootIds, BulkPermissionOptions options, IProgress<string>? progress, CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                throw new InvalidOperationException("Sign in to Second Life first.");
            }

            var observed = client.Objects.GetObserved();
            var parts = new List<WorldObjectSnapshot>();
            var seen = new HashSet<Guid>();
            foreach (var rootId in rootIds.Distinct())
            {
                var entity = observed.FirstOrDefault(candidate => candidate.Id == rootId);
                if (entity is null)
                {
                    continue;
                }

                var root = ResolveObservedRoot(entity, observed);
                foreach (var part in ResolveObservedLinkset(entity, observed))
                {
                    if (IsModifiable(part, root) && seen.Add(part.Id))
                    {
                        parts.Add(part);
                    }
                }
            }

            if (parts.Count == 0)
            {
                progress?.Report("Selection contains no editable contents.");
                return new BulkPermissionOutcome(0, 0, 0, 0, 0, 0, 0);
            }

            progress?.Report("Starting permission change requests...");
            var types = BulkPermissionTypes.AssetTypes(options.TypeMask);
            int matched = 0, sent = 0, confirmed = 0, unchanged = 0, skipped = 0, failed = 0;
            foreach (var part in parts)
            {
                token.ThrowIfCancellationRequested();
                var name = part.Properties?.Name is { Length: > 0 } partName ? partName : "object";
                progress?.Report($"Setting permissions on {(name.Length > 30 ? name[..30] : name)}");
                try
                {
                    var result = await client.Objects.UpdateInventoryPermissionsAsync(part.Id, types, options.NextOwnerMask, options.EveryoneMask, options.GroupMask, token).ConfigureAwait(true);
                    matched += result.Matched;
                    sent += result.Sent;
                    confirmed += result.Confirmed;
                    unchanged += result.Unchanged;
                    skipped += result.Skipped;
                }
                catch (Exception exception) when (exception is ObjectException or GridException or InvalidOperationException)
                {
                    failed++;
                    progress?.Report($"Could not change {name}: {exception.Message}");
                }
            }

            var outcome = new BulkPermissionOutcome(parts.Count, matched, sent, confirmed, unchanged, skipped, failed);
            DiagnosticsHub.Record("bulk-permissions", "Bulk permission change finished.", new
            {
                outcome.Objects,
                outcome.Matched,
                outcome.Sent,
                outcome.Confirmed,
                outcome.Unchanged,
                outcome.Skipped,
                outcome.Failed,
                nextOwnerMask = options.NextOwnerMask,
                everyoneMask = options.EveryoneMask,
                groupMask = options.GroupMask,
                types,
            });
            progress?.Report("Finished permission change requests.");
            return outcome;
        }
    }
}
