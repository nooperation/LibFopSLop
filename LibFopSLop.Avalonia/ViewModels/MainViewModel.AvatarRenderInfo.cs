using System.Diagnostics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// AR1: the AvatarRenderInfo accountant (llavatarrenderinfoaccountant.cpp) and the agent complexity notices
    /// (LLAvatarRenderNotifier, llavatarrendernotifier.cpp:51-277). Every connected region is scanned every 5 s; each
    /// region GETs the complexities other viewers reported every 15 s and POSTs ours every 60 s + 2 s per avatar.
    /// The scan only reads timers; the scene capture for a POST happens at most once a minute per region.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const double RenderInfoScanSeconds = 5.0;       // SECS_BETWEEN_REGION_SCANS
        private const double RenderInfoRequestSeconds = 15.0;   // SECS_BETWEEN_REGION_REQUEST
        private const double RenderInfoReportSeconds = 60.0;    // SECS_BETWEEN_REGION_REPORTS
        private const double SelfComplexityMinimumSeconds = 2.0;

        private sealed class RenderInfoRegion
        {
            public long NextRequest;
            public long NextReport;
            public bool RequestInFlight;
            public bool ReportInFlight;
            public int ReportedAvatars;
            public string? LastError;
        }

        private readonly Dictionary<ulong, RenderInfoRegion> _renderInfoRegions = [];
        private readonly Dictionary<Guid, int> _reportedAvatarComplexity = [];
        private readonly List<ulong> _renderInfoRegionScratch = [];
        private long _renderInfoNextScan;

        private AvatarComplexityNotifier _complexityNotifier = new(0);
        private long _complexityNoticeExpiry;
        private NotificationHistoryEntry? _complexityNotice;
        private (long Revision, long GeometryVersion, long TextureRevision, int? Cof) _selfComplexityKey = (-1, -1, -1, null);
        private long _selfComplexityNext;

        /// <summary>Complexity other viewers reported for each avatar (LLVOAvatar::mReportedVisualComplexity).</summary>
        public IReadOnlyDictionary<Guid, int> ReportedAvatarComplexity => _reportedAvatarComplexity;

        /// <summary>This agent's estimated complexity, as the notices show it (mVisualComplexity for self).</summary>
        public uint AgentComplexity => _complexityNotifier.LatestAgentComplexity;

        private void ResetRenderInfoAccountant()
        {
            _renderInfoRegions.Clear();
            _reportedAvatarComplexity.Clear();
            _renderInfoNextScan = 0;
            _complexityNotifier = new AvatarComplexityNotifier(NotifierNow());
            _complexityNoticeExpiry = 0;
            _complexityNotice = null;
            _selfComplexityKey = (-1, -1, -1, null);
            _hudNotifier = new HudComplexityNotifier();
            _hudNotice = null;
            _riggedHudWarned.Clear();
            _selfComplexityNext = 0;
        }

        private static long SecondsToTicks(double seconds) => (long)(seconds * Stopwatch.Frequency);

        private static double NotifierNow() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <summary>World tick: LLAvatarRenderInfoAccountant::idle plus the self complexity update.</summary>
        private void TickAvatarRenderInfo()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            UpdateSelfComplexity(now);
            if (_complexityNotice is not null && _complexityNoticeExpiry != 0 && now >= _complexityNoticeExpiry)
            {
                // The notifytip expired (ShowMyComplexityChanges seconds); the history row stays.
                _complexityNotice = null;
                _complexityNoticeExpiry = 0;
            }

            if (now < _renderInfoNextScan)
            {
                return;
            }

            _renderInfoNextScan = now + SecondsToTicks(RenderInfoScanSeconds);
            var agentRegion = client.Avatar.Location?.RegionHandle ?? 0;
            if (agentRegion == 0)
            {
                return;
            }

            var connected = _renderInfoRegionScratch;
            connected.Clear();
            connected.Add(agentRegion);
            try
            {
                foreach (var neighbor in client.Regions.Neighbors)
                {
                    if (neighbor != agentRegion)
                    {
                        connected.Add(neighbor);
                    }
                }
            }
            catch (InvalidOperationException)
            {
            }

            if (_renderInfoRegions.Count > connected.Count || HasDepartedRenderInfoRegion(connected))
            {
                foreach (var handle in _renderInfoRegions.Keys.ToArray())
                {
                    if (connected.Contains(handle) == false)
                    {
                        _renderInfoRegions.Remove(handle);
                    }
                }
            }

            Dictionary<ulong, Dictionary<Guid, AvatarRenderInfoEntry>>? reports = null;
            foreach (var handle in connected)
            {
                if (_renderInfoRegions.TryGetValue(handle, out var region) == false)
                {
                    // scanNewRegion: request at once, report on the following scan.
                    _renderInfoRegions[handle] = region = new RenderInfoRegion
                    {
                        NextRequest = now,
                        NextReport = now + SecondsToTicks(RenderInfoScanSeconds),
                    };
                }

                var regionKey = handle == agentRegion ? 0UL : handle;
                if (client.Regions.HasCapabilities(regionKey) == false)
                {
                    // Between a crossing and the destination's entry, or a child whose seed has not answered.
                    continue;
                }

                if (region.ReportInFlight == false && now >= region.NextReport)
                {
                    // One scene capture serves every region whose report is due this scan.
                    reports ??= CollectRenderInfoReports(agentRegion);
                    var agents = reports.TryGetValue(handle, out var found) ? found : s_noRenderInfoAgents;
                    _ = ReportRenderInfoAsync(client, regionKey, region, agents);
                }

                if (region.RequestInFlight == false && now >= region.NextRequest)
                {
                    region.NextRequest = now + SecondsToTicks(RenderInfoRequestSeconds);
                    _ = RequestRenderInfoAsync(client, regionKey, region);
                }
            }
        }

        private bool HasDepartedRenderInfoRegion(List<ulong> connected)
        {
            foreach (var handle in _renderInfoRegions.Keys)
            {
                if (connected.Contains(handle) == false)
                {
                    return true;
                }
            }

            return false;
        }

        private async Task RequestRenderInfoAsync(LibFopSLop.Client.SecondLifeClient client, ulong regionKey, RenderInfoRegion region)
        {
            region.RequestInFlight = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(RenderInfoRequestSeconds));
                var report = await client.Avatar.GetRenderInfoAsync(regionKey, timeout.Token);
                region.NextRequest = Stopwatch.GetTimestamp() + SecondsToTicks(RenderInfoRequestSeconds);
                region.LastError = null;
                foreach (var (agentId, weight) in report.Weights)
                {
                    _reportedAvatarComplexity[agentId] = weight;
                }

                if (report.ReportingCount is { } reporting && report.OverLimitCount is { } overLimit)
                {
                    UpdateComplexityNotificationRegion(reporting, overLimit);
                }

                DiagnosticsHub.Record("avatar-render-info", "AvatarRenderInfo GET.", new
                {
                    region = regionKey,
                    avatars = report.Weights.Count,
                    reporting = report.ReportingCount,
                    overLimit = report.OverLimitCount,
                });
            }
            catch (Exception error) when (error is GridException or InvalidOperationException or OperationCanceledException or HttpRequestException)
            {
                // Region without the capability or grants yet; the next scan retries after the request interval.
                region.LastError = error.Message;
            }
            finally
            {
                region.RequestInFlight = false;
            }
        }

        private async Task ReportRenderInfoAsync(
            LibFopSLop.Client.SecondLifeClient client,
            ulong regionKey,
            RenderInfoRegion region,
            Dictionary<Guid, AvatarRenderInfoEntry> agents)
        {
            // Longer intervals with many avatars around (:256).
            region.NextReport = Stopwatch.GetTimestamp() + SecondsToTicks(RenderInfoReportSeconds + (2.0 * agents.Count));
            region.ReportedAvatars = agents.Count;
            if (agents.Count == 0)
            {
                return;
            }

            region.ReportInFlight = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var error = await client.Avatar.ReportRenderInfoAsync(agents, regionKey, timeout.Token);
                region.LastError = error;
                DiagnosticsHub.Record("avatar-render-info", "AvatarRenderInfo POST.", new
                {
                    region = regionKey,
                    avatars = agents.Count,
                    tooComplex = agents.Values.Count(entry => entry.TooComplex),
                    error,
                });
            }
            catch (Exception error) when (error is GridException or InvalidOperationException or OperationCanceledException or HttpRequestException)
            {
                region.LastError = error.Message;
            }
            finally
            {
                region.ReportInFlight = false;
            }
        }

        private static readonly Dictionary<Guid, AvatarRenderInfoEntry> s_noRenderInfoAgents = [];

        /// <summary>
        /// Our complexity and too-complex flag for every mostly rezzed remote avatar, grouped by owning region (:230-253);
        /// avatars without a region handle (local content) count for the agent region. isTooComplex ignores the
        /// per-avatar Do Not Render override (that is a visual mute, not a complexity verdict).
        /// </summary>
        internal Dictionary<ulong, Dictionary<Guid, AvatarRenderInfoEntry>> CollectRenderInfoReports(ulong agentRegion)
        {
            var result = new Dictionary<ulong, Dictionary<Guid, AvatarRenderInfoEntry>>();
            var snapshot = RenderScene.Capture(includeAttachmentState: false);
            Dictionary<Guid, List<WorldSceneObject>>? wornByAvatar = null;
            var selfId = SelfId;
            var limit = _settings.WorldAvatarMaxComplexity;
            var areaLimit = (float)_settings.WorldAvatarMaxAttachmentArea;
            var complexityMode = _settings.WorldAvatarComplexityMode;
            var modes = _settings.WorldAvatarRenderModes;
            foreach (var avatar in snapshot.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar
                    || avatar.Id == selfId
                    || avatar.AppearanceLoaded == false)
                {
                    continue;
                }

                wornByAvatar ??= WorldAvatarComplexityEstimator.CollectWornByAvatar(snapshot);
                wornByAvatar.TryGetValue(avatar.Id, out var worn);
                worn ??= s_noWornObjects;
                var estimate = WorldAvatarComplexityEstimator.Estimate(worn, snapshot.Textures);
                var overLimit = limit > 0 && estimate.Total > limit;
                var overArea = limit > 0 && areaLimit > 0 && WorldAvatarComplexityEstimator.AttachmentSurfaceArea(worn) > areaLimit;
                var mode = modes.TryGetValue(avatar.Id, out var renderMode) && renderMode == WorldAvatarRenderMode.AlwaysRender
                    ? WorldAvatarRenderMode.AlwaysRender
                    : WorldAvatarRenderMode.Normal;
                var tooComplex = WorldAvatarMuting.IsJellyDoll(mode, overLimit, overArea, IsFriend(avatar.Id), complexityMode);
                var owner = avatar.RegionHandle != 0 ? avatar.RegionHandle : agentRegion;
                if (result.TryGetValue(owner, out var regionAgents) == false)
                {
                    result[owner] = regionAgents = [];
                }

                regionAgents[avatar.Id] = new AvatarRenderInfoEntry((int)Math.Min(estimate.Total, int.MaxValue), tooComplex);
            }

            return result;
        }

        /// <summary>LLAvatarRenderNotifier::updateNotificationRegion (:164-196).</summary>
        internal void UpdateComplexityNotificationRegion(int agentCount, int overLimit)
        {
            ShowComplexityNotice(_complexityNotifier.UpdateRegion(
                agentCount,
                overLimit,
                NotifierNow(),
                _complexityNotice is not null,
                _settings.ComplexityChangesPopUpDelay));
        }

        /// <summary>updateNotificationState + updateNotificationAgent with the rez status and COF version as inputs.</summary>
        internal void UpdateComplexityNotificationAgent(uint complexity, bool selfRezzed, int? cofVersion)
        {
            if (_settings.ShowMyComplexityChanges == 0)
            {
                return;
            }

            ShowComplexityNotice(_complexityNotifier.UpdateAgent(complexity, selfRezzed, cofVersion, NotifierNow()));
        }

        private void ShowComplexityNotice(AvatarComplexityNotice? notice)
        {
            if (notice is null)
            {
                return;
            }

            // Logged unconditionally upstream.
            DiagnosticsHub.Record("agent-complexity", notice.Name, new
            {
                complexity = notice.Complexity,
                agents = _complexityNotifier.LatestAgentsCount,
                overLimit = _complexityNotifier.LatestOverLimitAgents,
                overLimitPct = Math.Round(_complexityNotifier.LatestOverLimitPct, 1),
                notice.Text,
            });

            var expire = _settings.ShowMyComplexityChanges;
            if (expire == 0 || IsMouselook)
            {
                return;
            }

            // <unique combine="cancel_old"> on the AgentComplexityNotice context: the newer notice replaces the old one.
            Notifications.RemoveNamed(NotificationHistoryTab.System, "AgentComplexity");
            Notifications.RemoveNamed(NotificationHistoryTab.System, "AgentComplexityWithVisibility");
            _complexityNotice = new NotificationHistoryEntry(NotificationHistoryTab.System, notice.Name, "Avatar complexity", notice.Text, string.Empty, DateTimeOffset.UtcNow);
            _complexityNoticeExpiry = Stopwatch.GetTimestamp() + SecondsToTicks(expire);
            Notifications.Add(_complexityNotice);
            StatusDetail = notice.Text;
            Announcer.Announce(notice.Text, AnnouncementPriority.Polite);
        }

        /// <summary>
        /// Recomputes our own complexity and the HUD figures when the scene, textures or outfit changed (at most every 2 s)
        /// from our own attachment subtrees only, and feeds LLAvatarRenderNotifier::updateNotificationAgent (:233-277) and
        /// LLHUDRenderNotifier::updateNotificationHUD (:300-397). HUD attachments do not count toward our complexity
        /// (llvoavatar.cpp:11798).
        /// </summary>
        private void UpdateSelfComplexity(long now)
        {
            if (now < _selfComplexityNext || _settings.ShowMyComplexityChanges == 0)
            {
                return;
            }

            var selfId = SelfId;
            if (selfId == Guid.Empty)
            {
                return;
            }

            var version = RenderScene.CaptureVersion();
            var key = (version.Revision, version.AvatarGeometryVersion, version.TextureRevision, _selfCofVersion);
            if (key == _selfComplexityKey)
            {
                return;
            }

            if (RenderScene.CaptureAttachmentTrees(selfId) is not { } capture)
            {
                return;
            }

            _selfComplexityKey = key;
            _selfComplexityNext = now + SecondsToTicks(SelfComplexityMinimumSeconds);
            _selfWornScratch.Clear();
            _hudFigures.Clear();
            _hudTrees.Clear();
            foreach (var tree in capture.Trees)
            {
                if (WorldHudLayout.IsHudPoint(tree.Root.AttachmentPoint))
                {
                    _hudTrees.Add(tree);
                    var hud = WorldAvatarComplexityEstimator.EstimateHud(tree, capture.Textures);
                    _hudFigures.Add(HudComplexityFigures.From(hud, AttachmentItemIdFor(tree.Root.Id)));
                    WarnRiggedHud(tree);
                }
                else
                {
                    _selfWornScratch.AddRange(tree.Parts);
                }
            }

            var complexity = WorldAvatarComplexityEstimator.Estimate(_selfWornScratch, capture.Textures).Total;
            _selfWornScratch.Clear();
            UpdateComplexityNotificationAgent(complexity, capture.Avatar.AppearanceLoaded, _selfCofVersion);
            if (capture.Avatar.AppearanceLoaded)
            {
                // updateNotificationHUD waits for the wearables to load.
                UpdateHudComplexityNotification();
            }
        }

        private readonly List<WorldSceneObject> _selfWornScratch = [];
        private readonly List<HudComplexityFigures> _hudFigures = [];
        private readonly List<WorldAttachmentTree> _hudTrees = [];
        private readonly HashSet<Guid> _riggedHudWarned = [];
        private HudComplexityNotifier _hudNotifier = new();
        private NotificationHistoryEntry? _hudNotice;
        private long _hudNoticeExpiry;

        /// <summary>The latest HUD totals (diagnostics).</summary>
        public HudComplexityFigures HudComplexityTotal => _hudNotifier.Latest;

        private Guid AttachmentItemIdFor(Guid objectId)
        {
            return _session.Client is { } client
                && client.Objects.TryGetObservedById(objectId, out var observed)
                ? observed.AttachmentItemId
                : Guid.Empty;
        }

        private string AttachmentItemName(Guid itemId, Guid objectId)
        {
            if (itemId != Guid.Empty && InventoryCache.TryGetItem(itemId, out var item) && string.IsNullOrWhiteSpace(item.Name) == false)
            {
                return item.Name;
            }

            return _session.Client is { } client
                && client.Objects.TryGetObservedById(objectId, out var observed)
                && observed.Properties?.Name is { Length: > 0 } name
                ? name
                : "Object";
        }

        private void UpdateHudComplexityNotification()
        {
            var limits = new HudComplexityLimits(
                _settings.WorldAvatarMaxComplexity,
                _settings.RenderHUDObjectsWarning,
                _settings.RenderHUDTexturesWarning,
                _settings.RenderHUDOversizedTexturesWarning,
                _settings.RenderHUDTexturesMemoryWarning);
            var now = Stopwatch.GetTimestamp();
            if (_hudNotice is not null && now >= _hudNoticeExpiry)
            {
                _hudNotice = null;
            }

            var notice = _hudNotifier.Update(_hudFigures, limits, NotifierNow(), _hudNotice is not null, _settings.ComplexityChangesPopUpDelay);
            if (notice is null)
            {
                return;
            }

            string details;
            if (notice.ListIndex < 0 || notice.ListIndex >= _hudTrees.Count)
            {
                details = "Your HUD"; // hud_description_total
            }
            else
            {
                var root = _hudTrees[notice.ListIndex].Root;
                var name = AttachmentItemName(notice.ObjectId, root.Id);
                details = $"{name} (worn on {HudPointName(root.AttachmentPoint)})"; // hud_name_with_joint
            }

            var text = HudComplexityNotifier.NoticeText(notice.Level, details);
            var figures = notice.ListIndex >= 0 && notice.ListIndex < _hudFigures.Count ? _hudFigures[notice.ListIndex] : _hudNotifier.Latest;
            DiagnosticsHub.Record("hud-complexity", "HUDComplexityWarning", new
            {
                level = notice.Level.ToString(),
                text,
                figures.ObjectsCost,
                figures.ObjectsCount,
                figures.TexturesCost,
                figures.TexturesCount,
                figures.LargeTexturesCount,
                figures.TexturesMemoryBytes,
            });
            if (_settings.ShowMyComplexityChanges == 0)
            {
                return;
            }

            Notifications.RemoveNamed(NotificationHistoryTab.System, "HUDComplexityWarning");
            _hudNotice = new NotificationHistoryEntry(NotificationHistoryTab.System, "HUDComplexityWarning", "HUD complexity", text, string.Empty, DateTimeOffset.UtcNow);
            _hudNoticeExpiry = now + SecondsToTicks(_settings.ShowMyComplexityChanges);
            Notifications.Add(_hudNotice);
            StatusDetail = text;
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }

        /// <summary>The joint's translated name as the notices use it (LLTrans of the attachment point name).</summary>
        private static string HudPointName(byte point)
        {
            var attachmentPoint = (LibFopSLop.Client.AttachmentPoint)point;
            return AttachmentPoints.Find(attachmentPoint)?.Name ?? InventoryText.AttachmentPointName(attachmentPoint);
        }

        /// <summary>RiggedMeshAttachedToHUD (llvoavatar.cpp:11899-11907): once per attached object.</summary>
        private void WarnRiggedHud(WorldAttachmentTree tree)
        {
            if (_riggedHudWarned.Contains(tree.Root.Id))
            {
                return;
            }

            foreach (var part in tree.Parts)
            {
                if (part.Geometry?.Skin is null)
                {
                    continue;
                }

                _riggedHudWarned.Add(tree.Root.Id);
                var name = AttachmentItemName(AttachmentItemIdFor(tree.Root.Id), tree.Root.Id);
                var point = HudPointName(tree.Root.AttachmentPoint);
                var text = $"An object \"{name}\" attached to HUD point \"{point}\" contains rigged mesh. Rigged mesh objects are designed for "
                    + "attachment to the avatar. You will see this object but no one else will. If you want others to see this object, "
                    + "remove it and re-attach it to an avatar attachment point.";
                DiagnosticsHub.Record("hud-complexity", "RiggedMeshAttachedToHUD", new { name, point });
                AddSystemMessage(text, ChatMessageKind.Error);
                Notifications.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "RiggedMeshAttachedToHUD", "Rigged mesh on HUD", text, string.Empty, DateTimeOffset.UtcNow, isCaution: true));
                return;
            }
        }

        /// <summary>Forces the next tick to scan, request and report every region (diagnostics).</summary>
        internal void ForceRenderInfoScan()
        {
            _renderInfoNextScan = 0;
            foreach (var region in _renderInfoRegions.Values)
            {
                region.NextRequest = 0;
                region.NextReport = 0;
            }
        }

        internal object RenderInfoDiagnosticsSnapshot() => new
        {
            agentComplexity = _complexityNotifier.LatestAgentComplexity,
            shownComplexity = _complexityNotifier.ShownAgentComplexity,
            notifyOutfitLoading = _complexityNotifier.NotifyOutfitLoading,
            agents = _complexityNotifier.LatestAgentsCount,
            overLimit = _complexityNotifier.LatestOverLimitAgents,
            overLimitPct = Math.Round(_complexityNotifier.LatestOverLimitPct, 1),
            notice = _complexityNotice?.Message,
            regions = _renderInfoRegions.Select(pair => new
            {
                handle = pair.Key,
                reportedAvatars = pair.Value.ReportedAvatars,
                error = pair.Value.LastError,
            }).ToArray(),
            reported = _reportedAvatarComplexity.Count,
            hud = new
            {
                _hudNotifier.Latest.ObjectsCost,
                _hudNotifier.Latest.ObjectsCount,
                _hudNotifier.Latest.TexturesCost,
                _hudNotifier.Latest.TexturesCount,
                _hudNotifier.Latest.LargeTexturesCount,
                _hudNotifier.Latest.TexturesMemoryBytes,
                attachments = _hudFigures.Count,
                notice = _hudNotice?.Message,
            },
        };
    }
}
