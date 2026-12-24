namespace LibFopSLop.Client
{
    /// <summary>Which official URL entry recognised a link (<c>LLUrlRegistry</c>, llui/llurlregistry.cpp:41-91).</summary>
    public enum SlUrlKind
    {
        NoLink,
        Icon,
        InvalidSlurl,
        Slurl,
        SecondlifeUrl,
        SimpleSecondlifeUrl,
        Http,
        HttpLabel,
        AgentCompleteName,
        AgentLegacyName,
        AgentDisplayName,
        AgentUserName,
        AgentMention,
        Agent,
        Chat,
        Group,
        Parcel,
        Teleport,
        Region,
        WorldMap,
        ObjectIm,
        Place,
        Inventory,
        ExperienceProfile,
        Keybinding,
        GameController,
        SlApp,
        SlAppLabel,
        Email,
        IPv6,
    }

    /// <summary>A label that needs a name the matcher cannot know (the official entries' name-cache observers).</summary>
    public enum SlUrlLabelLookup
    {
        None,

        /// <summary>The resident's name in the viewer's name format, prefixed by the link's verb (<c>localize_slapp_label</c>).</summary>
        Agent,

        /// <summary>"Display Name (user.name)" (<c>LLAvatarName::getCompleteName(true, true)</c>).</summary>
        AgentCompleteName,

        /// <summary>"First Last" (<c>LLAvatarName::getLegacyName</c>).</summary>
        AgentLegacyName,

        AgentDisplayName,

        /// <summary>"user.name" (<c>LLAvatarName::getAccountName</c>).</summary>
        AgentUserName,

        Group,
        Experience,

        /// <summary>The parcel name from ParcelInfoReply, or "Region (x, y, z)" when the parcel has none.</summary>
        Parcel,

        /// <summary>A keybinding or game-controller link: the bound keys of the viewer's current input mode.</summary>
        KeyBinding,
    }

    /// <summary>How a link is underlined (<c>LLStyle::EUnderlineLink</c>).</summary>
    public enum SlUrlUnderline
    {
        Always,
        OnHover,
        Never,
    }

    /// <summary>
    /// One link found in text (<c>LLUrlMatch</c>): where it is, what it opens, and how the official viewer labels and
    /// styles it. Positions are UTF-16 indexes into the scanned text.
    /// </summary>
    public sealed record SlUrlMatch(
        int Start,
        int Length,
        SlUrlKind Kind,
        string Url,
        string Label,
        string Query,
        string Tooltip,
        string Location,
        Guid Id,
        SlUrlUnderline Underline,
        bool IsLink,
        SlUrlLabelLookup LabelLookup)
    {
        public int End => Start + Length;

        /// <summary>
        /// The resident's id for agent links, the group's for group links and so on (the third path part of
        /// <c>secondlife:///app/cmd/id/verb</c>), or empty.
        /// </summary>
        public Guid TargetId => Id;

        /// <summary>The verb of an agent or group link ("about", "im", "mention"...), or empty.</summary>
        public string Verb
        {
            get
            {
                var path = SlUri.Parse(Url).PathArray;
                return path.Count == 4 ? path[3] : string.Empty;
            }
        }

        /// <summary>A mention link is drawn as a highlighted name, not an underlined link (<c>LLUrlEntryAgentMention::getStyle</c>).</summary>
        public bool IsMention => Kind == SlUrlKind.AgentMention;
    }

    /// <summary>The names a label lookup needs; null means "not known yet" and the label reads "Loading...".</summary>
    public interface ISlUrlNameSource
    {
        string? FindAgentName(Guid agentId, SlUrlLabelLookup form);

        string? FindGroupName(Guid groupId);

        string? FindExperienceName(Guid experienceId);

        string? FindParcelLabel(Guid parcelId);

        /// <summary>
        /// The input mode keybinding labels describe (<c>LLViewerInput::getMode</c>): first_person, third_person,
        /// edit_avatar, sitting or flycam.
        /// </summary>
        string KeyboardMode => SlKeyBindings.DefaultMode;
    }
}
