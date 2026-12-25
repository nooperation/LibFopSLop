using System.Diagnostics;
using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// Hover tooltips (`ShowHoverTips`, default on). The visible text mirrors LLToolPie's
        /// tooltips: "L$price: " + name for a for-sale object or "(no name)", the resident name for
        /// an avatar or attachment, and "Land: name / Owner: owner" for land. Land tips follow
        /// `ShowLandHoverTip` (default off). Description and owner are still captured for `/hover`.
        /// </summary>
        public bool HoverTipsEnabled { get; set; } = true;

        /// <summary>ShowLandHoverTip (settings.xml:11088-11098) defaults to false.</summary>
        public bool LandHoverTipsEnabled { get; set; }

        private WorldHoverTip? _lastHoverTip;
        // Hover identity documents (name/description/owner/sale), the same RequestObjectPropertiesFamily
        // reply the official hover node fills from. Requests are best effort and rate-limited per object.
        private readonly Dictionary<Guid, ObjectPropertiesFamily> _hoverFamilyCache = [];
        private readonly Dictionary<Guid, long> _hoverFamilyRequests = [];
        // Resident names for hover owners, resolved in the background so the 500 ms tooltip refresh
        // can replace an initially unknown owner name.
        private readonly Dictionary<Guid, string> _hoverResolvedNames = [];
        private readonly HashSet<Guid> _hoverNameRequests = [];

        /// <summary>Diagnostics: the last hovered target and the text the shell showed.</summary>
        public WorldHoverTip? LastHoverTip => _lastHoverTip;

        public sealed record WorldHoverTip(
            Guid ObjectId,
            bool IsLand,
            Vector3 Position,
            string Text,
            string? Name,
            string? Description,
            string? OwnerName,
            bool ForSale,
            int SalePrice,
            long Timestamp);

        private sealed record HoverTargetInfo(
            string? Text,
            string? Name,
            string? Description,
            string? OwnerName,
            bool ForSale,
            int SalePrice);

        /// <summary>
        /// Resolves the tooltip text for a hovered target and records it for `/hover`. Passing
        /// hovering=false (pointer left, mouselook) clears the recorded tip.
        /// </summary>
        public string? UpdateHoverTip(Guid objectId, bool isLand, Vector3 position, bool hovering)
        {
            if (hovering == false || HoverTipsEnabled == false)
            {
                _lastHoverTip = null;
                return null;
            }

            var info = BuildHoverTarget(objectId, isLand);
            _lastHoverTip = new WorldHoverTip(
                objectId,
                isLand,
                position,
                info?.Text ?? string.Empty,
                info?.Name,
                info?.Description,
                info?.OwnerName,
                info?.ForSale ?? false,
                info?.SalePrice ?? 0,
                Stopwatch.GetTimestamp());
            return info?.Text;
        }

        private HoverTargetInfo? BuildHoverTarget(Guid objectId, bool isLand)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            if (isLand == true)
            {
                var parcel = client.Parcels.Current;
                if (parcel is null || LandHoverTipsEnabled == false)
                {
                    return null;
                }

                var landOwner = parcel.IsGroupOwned == true
                    ? null
                    : ResolveHoverOwnerName(parcel.OwnerId);
                var publicOwner = parcel.OwnerId == Guid.Empty && parcel.IsGroupOwned == false;
                var text = ComposeLandHoverTip(parcel.Name, landOwner, parcel.IsGroupOwned, publicOwner);
                return new HoverTargetInfo(
                    text,
                    string.IsNullOrWhiteSpace(parcel.Name) ? "Land" : parcel.Name,
                    Description: null,
                    landOwner,
                    parcel.ForSale,
                    parcel.SalePrice);
            }

            if (objectId == Guid.Empty || objectId == _selfId)
            {
                return null;
            }

            if (RenderScene.TryGetObject(objectId, out var sceneObject)
                && sceneObject is not null)
            {
                if (sceneObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    var avatarName = DisplayNameFor(objectId, string.Empty);
                    // TooltipPerson when the name cache has not resolved the resident yet.
                    return new HoverTargetInfo(
                        string.IsNullOrWhiteSpace(avatarName) ? "Person" : avatarName,
                        avatarName,
                        Description: null,
                        OwnerName: avatarName,
                        ForSale: false,
                        SalePrice: 0);
                }

                if (sceneObject.AttachmentPoint != 0)
                {
                    // The official resolves an attachment to its avatar's tooltip
                    // (LLToolPie::handleTooltipObject: getRootEdit()->getParent()).
                    foreach (var avatarId in _nameTagDirectory.AvatarIds)
                    {
                        if (avatarId != objectId && RenderScene.HasAvatarAncestor(objectId, avatarId))
                        {
                            var wearer = DisplayNameFor(avatarId, string.Empty);
                            return new HoverTargetInfo(
                                string.IsNullOrWhiteSpace(wearer) ? "Person" : wearer,
                                wearer,
                                Description: null,
                                OwnerName: wearer,
                                ForSale: false,
                                SalePrice: 0);
                        }
                    }
                }
            }

            // Keyed lookups (this runs on the 500 ms hover timer; copying the whole object table and scanning it
            // per parent hop cost O(objects) on the UI thread). Parents share the child's region.
            client.Objects.TryGetObservedById(objectId, out var entity);
            var root = entity;
            for (var depth = 0; root is not null && root.ParentLocalId != 0 && depth < 32; depth++)
            {
                if (client.Objects.TryGetObservedByLocalId(root.RegionHandle, root.ParentLocalId, out var parent) == false)
                {
                    break;
                }

                root = parent;
            }

            var properties = root?.Properties ?? entity?.Properties;
            var familyId = root?.Id ?? objectId;
            var familyCached = _hoverFamilyCache.TryGetValue(familyId, out var family);
            if (familyCached == false)
            {
                RequestHoverFamily(familyId);
            }

            string? name = null;
            string? description = null;
            string? ownerName = null;
            var forSale = false;
            var salePrice = 0;
            // The radar snapshot already carries the update name/description and a resolved owner
            // when one of the existing flows looked it up.
            if (_objectMap.TryGetValue(objectId, out var radarObject))
            {
                name = radarObject.Name;
                description = radarObject.Description;
                ownerName = radarObject.OwnerName;
            }

            if (familyCached == true && family is not null)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = family.Name;
                }

                if (string.IsNullOrWhiteSpace(description))
                {
                    description = family.Description;
                }

                if (string.IsNullOrWhiteSpace(ownerName) && family.OwnerId != Guid.Empty)
                {
                    ownerName = ResolveHoverOwnerName(family.OwnerId);
                }

                forSale = (ObjectSaleType)family.SaleType != ObjectSaleType.NotForSale;
                salePrice = family.SalePrice;
            }
            else if (properties is not null)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = properties.Name;
                }

                if (string.IsNullOrWhiteSpace(description))
                {
                    description = properties.Description;
                }

                if (string.IsNullOrWhiteSpace(ownerName)
                    && properties.OwnerId != Guid.Empty)
                {
                    ownerName = ResolveHoverOwnerName(properties.OwnerId);
                }

                forSale = (ObjectSaleType)properties.SaleType != ObjectSaleType.NotForSale;
                salePrice = properties.SalePrice;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                name = entity?.Text;
            }

            return new HoverTargetInfo(
                ComposeObjectHoverTip(name, forSale, salePrice),
                name,
                description,
                ownerName,
                forSale,
                salePrice);
        }

        /// <summary>
        /// Resolves an owner name from the local roster first, then asks the name service once and
        /// caches the answer; the tooltip refresh picks it up on the next tick.
        /// </summary>
        private string? ResolveHoverOwnerName(Guid ownerId)
        {
            if (ownerId == Guid.Empty)
            {
                return null;
            }

            // Under @shownames this is the stand-in, which needs no lookup
            var local = DisplayNameFor(ownerId, string.Empty);
            if (string.IsNullOrWhiteSpace(local) == false)
            {
                return local;
            }

            if (_hoverResolvedNames.TryGetValue(ownerId, out var cached))
            {
                return cached;
            }

            if (_hoverNameRequests.Add(ownerId) == true)
            {
                _ = ResolveHoverOwnerNameAsync(ownerId);
            }

            return null;
        }

        private async Task ResolveHoverOwnerNameAsync(Guid ownerId)
        {
            try
            {
                var names = await ResolveResidentNamesAsync([ownerId], _sessionLifetime.Token)
                    .ConfigureAwait(true);
                if (names.TryGetValue(ownerId, out var name) == true && string.IsNullOrWhiteSpace(name) == false)
                {
                    if (_hoverResolvedNames.Count >= 256)
                    {
                        _hoverResolvedNames.Clear();
                    }

                    _hoverResolvedNames[ownerId] = name;
                }
            }
            catch (Exception)
            {
                // Names are cosmetic for a tooltip; a failed lookup leaves the unknown fallback.
            }
        }

        /// <summary>
        /// Requests the hover identity document once per object per minute; the open tooltip's
        /// 500 ms refresh replaces the placeholder once the reply is cached.
        /// </summary>
        private void RequestHoverFamily(Guid objectId)
        {
            if (objectId == Guid.Empty || _session.Client is null)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_hoverFamilyRequests.TryGetValue(objectId, out var requested)
                && Stopwatch.GetElapsedTime(requested, now).TotalSeconds < 60)
            {
                return;
            }

            _hoverFamilyRequests[objectId] = now;
            _ = FetchHoverFamilyAsync(objectId);
        }

        private async Task FetchHoverFamilyAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var family = await client.Objects
                    .GetPropertiesFamilyAsync(objectId, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                if (_hoverFamilyCache.Count >= 256)
                {
                    _hoverFamilyCache.Clear();
                }

                _hoverFamilyCache[objectId] = family;
            }
            catch (Exception)
            {
                // Hover is best effort: a refused or timed-out reply leaves the placeholder text.
            }
        }

        /// <summary>
        /// The official object tooltip: the sale price as a "L$500: " prefix (TooltipPrice) and the
        /// object name, or "(no name)" (TooltipNoName). Exposed for tests.
        /// </summary>
        internal static string ComposeObjectHoverTip(string? name, bool forSale, int salePrice)
        {
            var label = string.IsNullOrWhiteSpace(name) ? "(no name)" : name.Trim();
            return forSale == true && salePrice > 0
                ? $"L${salePrice:N0}: {label}"
                : label;
        }

        /// <summary>
        /// The official land tooltip: "Land: name" then "Owner: owner", with "Public" for public
        /// land and "(Group)" after a group-owned parcel's name. Exposed for tests.
        /// </summary>
        internal static string ComposeLandHoverTip(
            string? name,
            string? ownerName,
            bool groupOwned,
            bool publicOwner)
        {
            var landName = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();
            var owner = publicOwner == true
                ? "Public"
                : (string.IsNullOrWhiteSpace(ownerName) ? "Unknown" : ownerName.Trim())
                    + (groupOwned == true ? " (Group)" : string.Empty);
            return $"Land: {landName}\nOwner: {owner}";
        }
    }
}
