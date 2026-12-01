namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// AvatarPropertiesReply (Low 171), the legacy profile the viewer still requests through
    /// <see cref="AvatarPropertiesRequest"/> for its legacy profile panel. About text is a Variable 2 string.
    /// </summary>
    public sealed record SimLegacyAvatarProfile(
        Guid AgentId,
        Guid AvatarId,
        Guid ImageId,
        Guid FirstLifeImageId,
        Guid PartnerId,
        string AboutText,
        string FirstLifeAboutText,
        string BornOn,
        string ProfileUrl,
        byte CharterMemberIndex,
        string CharterMemberText,
        uint Flags)
    {
        public override string ToString()
        {
            return nameof(SimLegacyAvatarProfile);
        }
    }

    /// <summary>One AvatarGroupsReply row.</summary>
    public sealed record SimAvatarGroup(ulong GroupPowers, bool AcceptNotices, string GroupTitle, Guid GroupId, string GroupName, Guid GroupInsigniaId)
    {
        public override string ToString()
        {
            return nameof(SimAvatarGroup);
        }
    }

    /// <summary>
    /// AvatarGroupsReply (Low 173): the groups another resident lists in their profile. The simulator sends it alongside
    /// AvatarPropertiesReply; the viewer only logs it, but it is the only UDP source of another avatar's group titles.
    /// </summary>
    public sealed record SimAvatarGroups(Guid AgentId, Guid AvatarId, IReadOnlyList<SimAvatarGroup> Groups, bool ListInProfile)
    {
        public override string ToString()
        {
            return nameof(SimAvatarGroups);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>AvatarPropertiesRequest: agent, session and the avatar being asked about; the viewer sends it reliable.</summary>
        internal static byte[] AvatarPropertiesRequest(Guid agent, Guid session, Guid avatarId)
        {
            var body = AgentBody(agent, session, GuidSize);
            WriteGuid(body.AsSpan(AgentDataSize), avatarId);
            return body;
        }

        internal static bool TryReadAvatarGroupsReply(ReadOnlySpan<byte> body, out SimAvatarGroups groups)
        {
            groups = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var avatarId) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimAvatarGroup[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt64(out var powers) == false
                    || reader.TryBool(out var acceptNotices) == false
                    || reader.TryString8(out var title) == false
                    || reader.TryGuid(out var groupId) == false
                    || reader.TryString8(out var groupName) == false
                    || reader.TryGuid(out var insignia) == false)
                {
                    return false;
                }

                rows[index] = new SimAvatarGroup(powers, acceptNotices, title, groupId, groupName, insignia);
            }

            if (reader.TryBool(out var listInProfile) == false || reader.AtEnd == false)
            {
                return false;
            }

            groups = new SimAvatarGroups(agentId, avatarId, Array.AsReadOnly(rows), listInProfile);
            return true;
        }

        internal static bool TryReadLegacyAvatarProfile(ReadOnlySpan<byte> body, out SimLegacyAvatarProfile profile)
        {
            profile = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var avatarId) == false
                || reader.TryGuid(out var imageId) == false
                || reader.TryGuid(out var firstLifeImageId) == false
                || reader.TryGuid(out var partnerId) == false
                || reader.TryString16(out var aboutText) == false
                || reader.TryString8(out var firstLifeAboutText) == false
                || reader.TryString8(out var bornOn) == false
                || reader.TryString8(out var profileUrl) == false)
            {
                return false;
            }

            // CharterMember is usually a single byte index, but older data servers send a string.
            if (reader.TryBinary8(out var charterMember) == false)
            {
                return false;
            }

            byte charterIndex = 0;
            var charterText = string.Empty;
            if (charterMember.Length == 1)
            {
                charterIndex = charterMember[0];
            }
            else if (charterMember.Length > 1)
            {
                var terminator = charterMember.IndexOf((byte)0);
                charterText = System.Text.Encoding.UTF8.GetString(terminator < 0 ? charterMember : charterMember[..terminator]);
            }

            if (reader.TryUInt32(out var flags) == false || reader.AtEnd == false)
            {
                return false;
            }

            profile = new SimLegacyAvatarProfile(agentId, avatarId, imageId, firstLifeImageId, partnerId, aboutText, firstLifeAboutText, bornOn, profileUrl, charterIndex, charterText, flags);
            return true;
        }
    }
}
