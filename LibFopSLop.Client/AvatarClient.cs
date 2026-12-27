using System.Text;
using System.Xml;

namespace LibFopSLop.Client
{
    /// <summary>Region-local avatar position plus the region handle needed to build global coordinates.</summary>
    public sealed record AvatarLocation(ulong RegionHandle, System.Numerics.Vector3 Position)
    {
        // A region handle stores the region's grid origin in metres as two 32-bit halves.
        public double GlobalX => ((RegionHandle >> 32) & 0xFFFF_FFFF) + Position.X;
        public double GlobalY => (RegionHandle & 0xFFFF_FFFF) + Position.Y;
        public double GlobalZ => Position.Z;
    }

    /// <summary>
    /// The simulator's latest motion sample for this avatar. Velocity and acceleration are what the simulator expects the
    /// viewer to extrapolate with until the next update; SinceUpdate and SincePacket measure the session clock at read time.
    /// Scale is the body size from the last full update (zero until one arrives). Version increments with every accepted
    /// sample so callers can tell a new update from a re-read.
    /// </summary>
    public sealed record AvatarMotion(
        ulong RegionHandle,
        System.Numerics.Vector3 Position,
        System.Numerics.Vector3 Velocity,
        System.Numerics.Vector3 Acceleration,
        float TimeDilation,
        System.Numerics.Vector3 Scale,
        TimeSpan SinceUpdate,
        TimeSpan SincePacket,
        long Version);

    public sealed class AvatarClient
    {
        public const int MaximumProfileDescriptionBytes = 65000;
        public const int MaximumResidentNotesBytes = 65530;
        private readonly SecondLifeClient _client;

        internal AvatarClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Known as soon as the grid has accepted the sign-in.</summary>
        public Guid Id => _client.GetStartedSession().CurrentLogin?.Agent ?? throw new InvalidOperationException("This operation requires a connected session.");

        /// <summary>
        /// Last observed region-local position, or null before the simulator sends this avatar or while no session is
        /// connected (a teleport failure or logout can land between a caller's own connected check and this read).
        /// </summary>
        public AvatarLocation? Location => _client.GetConnectedSessionOrNull()?.CurrentLocation;

        /// <summary>The latest simulator position, velocity and acceleration for dead reckoning, or null while seated or unknown.</summary>
        public AvatarMotion? Motion => GetConnectedSession().CurrentMotion;

        /// <summary>The current heading maintained by the existing movement controller.</summary>
        public System.Numerics.Vector3 Heading => GetConnectedSession().CurrentHeading;

        /// <summary>The region-local root id of this avatar, 0 until its first ObjectUpdate arrives.</summary>
        public uint LocalId => GetConnectedSession().SelfAvatarLocalId;

        /// <summary>
        /// AvatarRenderInfo GET for a connected region (0 = the agent's region; llavatarrenderinfoaccountant.cpp:77-191):
        /// the complexity other viewers report for each avatar there, and for the agent's region how many reporting
        /// viewers render this agent over their complexity limit. The viewer polls every 15 s per region.
        /// </summary>
        public Task<LibFopSLop.Protocol.Http.AvatarRenderInfoReport> GetRenderInfoAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().GetAvatarRenderInfoAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// AvatarRenderInfo POST for a connected region (:194-316): this viewer's computed complexity for each avatar in
        /// that region and whether it renders them as jelly dolls. The viewer reports every 60 s + 2 s per avatar.
        /// Returns the region's error text, or null.
        /// </summary>
        public Task<string?> ReportRenderInfoAsync(
            IReadOnlyDictionary<Guid, LibFopSLop.Protocol.Http.AvatarRenderInfoEntry> agents,
            ulong regionHandle = 0,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(agents);
            return GetConnectedSession().PostAvatarRenderInfoAsync(regionHandle, agents, cancellationToken);
        }

        /// <summary>
        /// Name-value pairs delivered for an avatar: FirstName, LastName and Title from a full object
        /// update or a NameValuePair message (other viewers draw the group-title name-tag line from
        /// Title), plus any script-set pairs. False when the avatar is untracked or carries none.
        /// </summary>
        public bool TryGetNameValues(Guid avatarId, out IReadOnlyDictionary<string, string>? nameValues)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            nameValues = null;
            return _client.GetConnectedSessionOrNull() is { } session
                && session.TryGetAvatarNameValues(avatarId, out nameValues);
        }

        /// <summary>
        /// The avatars around, the own one included, as the simulator last described them. <see cref="ObjectsClient.GetObserved"/>
        /// holds no avatars. Empty while not connected.
        /// </summary>
        public IReadOnlyList<SceneEntity> GetObserved()
        {
            return _client.GetConnectedSessionOrNull()?.ObservedAvatars ?? [];
        }

        /// <summary>An avatar that is around, or null.</summary>
        public SceneEntity? FindObserved(Guid avatarId)
        {
            return _client.GetConnectedSessionOrNull()?.FindAvatar(avatarId);
        }

        /// <summary>The root of the object an avatar sits on; null while it sits on none, or on the ground.</summary>
        public WorldObjectSnapshot? FindSeat(Guid avatarId)
        {
            return _client.GetConnectedSessionOrNull() is { } session && session.FindAvatar(avatarId) is { } avatar ? session.FindSeat(avatar) : null;
        }

        /// <summary>Where an avatar is in its region, on its seat when it sits; null when that is not known.</summary>
        public AvatarLocation? FindLocation(Guid avatarId)
        {
            return _client.GetConnectedSessionOrNull() is { } session
                && session.FindAvatar(avatarId) is { } avatar
                && session.GetAvatarPosition(avatar) is { } position
                    ? new AvatarLocation(avatar.RegionHandle, position)
                    : null;
        }

        /// <summary>
        /// Reads a resident profile through the AgentProfile capability, which is the viewer's current profile path.
        /// The legacy AvatarPropertiesRequest/Reply pair remains available as <see cref="GetProfileAsync"/>.
        /// </summary>
        public Task<Protocol.Http.AgentProfileDocument> GetAgentProfileAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetAgentProfileAsync(agentId, cancellationToken);
        }
        public Task<ResidentProfile> GetProfileAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetResidentProfileAsync(agentId, cancellationToken);
        }

        /// <summary>Reads this account's directory settings through the UserInfo capability.</summary>
        public Task<AccountUserInfo> GetUserInfoAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().GetUserInfoAsync(cancellationToken);
        }

        /// <summary>Changes this account's directory visibility through the UserInfo capability.</summary>
        public Task<bool> SetDirectoryVisibilityAsync(string visibility, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(visibility);
            return GetConnectedSession().SetDirectoryVisibilityAsync(visibility, cancellationToken);
        }
        /// <summary>
        /// Requests the legacy UDP profile (AvatarPropertiesRequest) the viewer uses for its legacy profile panel. Modern
        /// profile fields come from <see cref="GetProfileAsync"/> over the AgentProfile capability.
        /// </summary>
        public Task<LegacyAvatarProfile> GetLegacyProfileAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetLegacyAvatarProfileAsync(agentId, cancellationToken);
        }

        /// <summary>
        /// Requests the groups another resident lists in their profile (AvatarGroupsReply, sent alongside the legacy profile
        /// reply). Group titles and listed-in-profile state come back; nothing is changed.
        /// </summary>
        public Task<LegacyAvatarGroups> GetLegacyGroupsAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetLegacyAvatarGroupsAsync(agentId, cancellationToken);
        }

        /// <summary>Changes only the logged-in avatar's Second Life description and confirms exact profile readback.</summary>
        public Task<ResidentProfile> SetAboutAsync(string text, CancellationToken cancellationToken = default)
        {
            ValidateProfileText(text, MaximumProfileDescriptionBytes);
            return GetConnectedSession().SetResidentAboutAsync(text, cancellationToken);
        }

        /// <summary>Changes only the logged-in avatar's first-life description and confirms exact profile readback.</summary>
        public Task<ResidentProfile> SetFirstLifeAboutAsync(string text, CancellationToken cancellationToken = default)
        {
            ValidateProfileText(text, MaximumProfileDescriptionBytes);
            return GetConnectedSession().SetResidentFirstLifeAboutAsync(text, cancellationToken);
        }

        /// <summary>Changes this account's private notes about a resident, not that resident's public profile.</summary>
        public Task<ResidentProfile> SetNotesAsync(Guid agentId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            ValidateProfileText(text, MaximumResidentNotesBytes);
            return GetConnectedSession().SetResidentNotesAsync(agentId, text, cancellationToken);
        }

        public Task<ResidentProfile> SetHideAgeAsync(bool hideAge, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetResidentProfileSettingAsync(ResidentProfileField.HideAge, hideAge, cancellationToken);
        }

        public Task<ResidentProfile> SetAllowPublishAsync(bool allowPublish, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetResidentProfileSettingAsync(ResidentProfileField.AllowPublish, allowPublish, cancellationToken);
        }

        /// <summary>Uploads caller-encoded JPEG2000 bytes to the logged-in avatar's profile and confirms the asset by readback.</summary>
        public Task<ResidentProfile> UploadProfileImageAsync(ReadOnlyMemory<byte> jpeg2000, ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().UploadResidentProfileImageAsync(jpeg2000, kind, cancellationToken);
        }

        /// <summary>Assigns an existing image asset to the logged-in avatar's profile and confirms it by readback.</summary>
        public Task<ResidentProfile> SetProfileImageAsync(Guid imageAssetId, ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(imageAssetId, Guid.Empty);
            return GetConnectedSession().SetResidentProfileImageAsync(imageAssetId, kind, cancellationToken);
        }

        /// <summary>Clears the logged-in avatar's profile image and confirms the cleared field by readback.</summary>
        public Task<ResidentProfile> RemoveProfileImageAsync(ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RemoveResidentProfileImageAsync(kind, cancellationToken);
        }

        /// <summary>Reads another avatar's classified headers through the avatarclassifiedsrequest generic method.</summary>
        public Task<IReadOnlyList<AvatarClassifiedSummary>> GetClassifiedsAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetAvatarClassifiedsAsync(agentId, cancellationToken);
        }

        /// <summary>Reads one pick through the pickinforequest generic method.</summary>
        public Task<AvatarPick> GetPickAsync(Guid creatorId, Guid pickId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(creatorId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(pickId, Guid.Empty);
            return GetConnectedSession().GetAvatarPickAsync(creatorId, pickId, cancellationToken);
        }

        /// <summary>Reads one classified through ClassifiedInfoRequest and confirms the reply by identity.</summary>
        public Task<AvatarClassified> GetClassifiedAsync(Guid classifiedId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            return GetConnectedSession().GetAvatarClassifiedAsync(classifiedId, cancellationToken);
        }

        /// <summary>Creates (null id) or edits a classified and confirms the stored row by ClassifiedInfoRequest.</summary>
        public Task<AvatarClassified> SaveClassifiedAsync(ClassifiedDraft draft, Guid? classifiedId = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(draft);
            return GetConnectedSession().SaveClassifiedAsync(classifiedId, draft, cancellationToken);
        }

        /// <summary>Deletes a classified; the dataserver sends no direct reply.</summary>
        public Task DeleteClassifiedAsync(Guid classifiedId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            return GetConnectedSession().DeleteClassifiedAsync(classifiedId, cancellationToken);
        }

        /// <summary>Reads a classified's six click counters through SearchStatRequest.</summary>
        public Task<Protocol.Http.ClassifiedStats> GetClassifiedStatsAsync(Guid classifiedId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            return GetConnectedSession().GetClassifiedStatsAsync(classifiedId, cancellationToken);
        }

        /// <summary>Reports a teleport, map or profile classified click through SearchStatTracking.</summary>
        public Task TrackClassifiedClickAsync(
            string type,
            bool fromSearch,
            Guid classifiedId,
            Guid parcelId,
            (double X, double Y, double Z) destination,
            string regionName,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            return GetConnectedSession().TrackClassifiedClickAsync(type, fromSearch, classifiedId, parcelId, destination, regionName, cancellationToken);
        }

        /// <summary>Creates a pick when pickId is null, otherwise edits it, then confirms the stored fields by readback.</summary>
        public Task<AvatarPick> SavePickAsync(AvatarPickDraft draft, Guid? pickId = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(draft);
            return GetConnectedSession().SaveAvatarPickAsync(pickId, draft, cancellationToken);
        }

        /// <summary>Deletes one of the logged-in avatar's picks and confirms it can no longer be read.</summary>
        public Task DeletePickAsync(Guid pickId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(pickId, Guid.Empty);
            return GetConnectedSession().DeleteAvatarPickAsync(pickId, cancellationToken);
        }

        private static void ValidateProfileText(string text, int maximumBytes)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.Any(character => char.IsControl(character) == true && character is not ('\r' or '\n' or '\t')) == true)
            {
                throw new ArgumentException("Use profile text without unsupported control characters.", nameof(text));
            }

            try
            {
                XmlConvert.VerifyXmlChars(text);
                var bytes = new UTF8Encoding(false, true).GetByteCount(text);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, maximumBytes, nameof(text));
            }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Use valid Unicode for profile text.", nameof(text), error);
            }
            catch (XmlException error)
            {
                throw new ArgumentException("Use profile text compatible with LLSD XML.", nameof(text), error);
            }
        }
    }
}
