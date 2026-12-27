namespace LibFopSLop.Protocol.Http
{
    public sealed class RegionCapabilities
    {
        private readonly Dictionary<string, Uri> _grants;

        internal RegionCapabilities(Dictionary<string, Uri> grants)
        {
            _grants = grants;
            WebFaults.Learn(grants);
            Names = Array.AsReadOnly(grants.Keys.Order(StringComparer.Ordinal).ToArray());
        }

        public IReadOnlyList<string> Names { get; }

        public bool Contains(string name)
        {
            return _grants.ContainsKey(name);
        }

        /// <summary>These grants and the ones only the later answer has.</summary>
        internal RegionCapabilities With(RegionCapabilities later)
        {
            var grants = new Dictionary<string, Uri>(_grants, StringComparer.Ordinal);
            foreach (var (name, url) in later._grants)
            {
                grants.TryAdd(name, url);
            }

            return new RegionCapabilities(grants);
        }

        internal Uri? Find(string name)
        {
            return _grants.GetValueOrDefault(name);
        }

        // Protocol identifiers from buildCapabilityNames and AISAPI::getCapNames.
        public static IReadOnlyList<string> ViewerSeedNames { get; } = Array.AsReadOnly(new[]
        {
            "AbuseCategories", "AcceptFriendship", "AcceptGroupInvite", "AgentPreferences", "AgentProfile", "AgentState",
            "AttachmentResources", "AvatarPickerSearch", "AvatarRenderInfo", "CharacterProperties", "ChatSessionRequest",
            "PersistentChatConversationsRequest", "PersistentChatHistoryRequest", "CopyInventoryFromNotecard", "CreateInventoryCategory",
            "DeclineFriendship", "DeclineGroupInvite", "DispatchRegionInfo", "DirectDelivery", "EnvironmentSettings", "EstateAccess",
            "EstateChangeInfo", "EventQueueGet", "ExtEnvironment", "FetchLib2", "FetchLibDescendents2", "FetchInventory2",
            "FetchInventoryDescendents2", "IncrementCOFVersion", "CreateTaskInventoryItem", "RequestTaskInventory", "InventoryAPIv3",
            "LibraryAPIv3", "InterestList", "InventoryThumbnailUpload", "GetDisplayNames", "GetExperiences", "AgentExperiences",
            "FindExperienceByName", "GetExperienceInfo", "GetAdminExperiences", "GetCreatorExperiences", "ExperiencePreferences",
            "GroupExperiences", "UpdateExperience", "IsExperienceAdmin", "IsExperienceContributor", "RegionExperiences", "ExperienceQuery",
            "GetMetadata", "GetObjectCost", "GetObjectPhysicsData", "GroupAPIv1", "GroupMemberData", "GroupProposalBallot", "HomeLocation",
            "LandResources", "LSLSyntax", "MapLayer", "MapLayerGod", "MeshUploadFlag", "ModifyMaterialParams", "ModifyRegion",
            "NavMeshGenerationStatus", "NewFileAgentInventory", "ObjectAnimation", "ObjectMedia", "ObjectMediaNavigate",
            "ObjectNavMeshProperties", "ParcelPropertiesUpdate", "ParcelVoiceInfoRequest", "ProductInfoRequest", "ProvisionVoiceAccountRequest",
            "VoiceSignalingRequest", "ReadOfflineMsgs", "RegionObjects", "RegionSchedule", "RemoteParcelRequest", "RenderMaterials",
            "RequestTextureDownload", "ResourceCostSelected", "RetrieveNavMeshSrc", "ScriptDefinitions", "SearchStatRequest",
            "SearchStatTracking", "SendPostcard", "SendUserReport", "SendUserReportWithScreenshot", "ServerReleaseNotes", "SetDisplayName",
            "SimConsoleAsync", "SimulatorFeatures", "SpatialVoiceModerationRequest", "StartGroupProposal", "TerrainNavMeshProperties",
            "TextureStats", "UntrustedSimulatorMessage", "UpdateAgentInformation", "UpdateAgentLanguage", "UpdateAvatarAppearance",
            "UpdateGestureAgentInventory", "UpdateGestureTaskInventory", "UpdateNotecardAgentInventory", "UpdateNotecardTaskInventory",
            "UpdateScriptAgent", "UpdateScriptTask", "UpdateSettingsAgentInventory", "UpdateSettingsTaskInventory", "UploadAgentProfileImage",
            "UpdateMaterialAgentInventory", "UpdateMaterialTaskInventory", "UploadBakedTexture", "UserInfo", "ViewerAsset", "ViewerBenefits",
            "ViewerMetrics", "ViewerStartAuction", "ViewerStats",
        });
    }
}
