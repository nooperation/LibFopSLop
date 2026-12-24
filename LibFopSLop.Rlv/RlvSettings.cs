namespace LibFopSLop.Rlv
{
    /// <summary>
    /// The user's RLV choices the reference keeps as settings, with its defaults. The host sets them from its own
    /// preferences; the engine reads them each time they matter.
    /// </summary>
    public sealed class RlvSettings
    {
        private volatile bool _canOoc = true;
        private volatile bool _showEllipsis = true;
        private volatile bool _forbidGiveToRlv;
        private volatile bool _noSetEnv;
        private volatile bool _sharedWear = true;
        private volatile bool _temporaryAttachments = true;

        /// <summary>
        /// <c>RestrainedLoveCanOOC</c>: under <c>@sendchat</c> and <c>@recvchat</c>, chat in double brackets
        /// ("((like this))") still goes through.
        /// </summary>
        public bool CanOoc
        {
            get => _canOoc;
            set => _canOoc = value;
        }

        /// <summary>
        /// <c>RestrainedLoveShowEllipsis</c>: chat the user may not send or read becomes "..."; when false it is
        /// dropped instead.
        /// </summary>
        public bool ShowEllipsis
        {
            get => _showEllipsis;
            set => _showEllipsis = value;
        }

        /// <summary>
        /// <c>RestrainedLoveForbidGiveToRLV</c>: folders offered for <c>#RLV</c> stay in the normal inventory. Scripts
        /// read it with <c>@getdebug_restrainedloveforbidgivetorlv</c>.
        /// </summary>
        public bool ForbidGiveToRlv
        {
            get => _forbidGiveToRlv;
            set => _forbidGiveToRlv = value;
        }

        /// <summary>
        /// <c>RestrainedLoveNoSetEnv</c>: no object may hold <c>@setenv</c>, so none can lock the user's environment.
        /// Scripts read it with <c>@getdebug_restrainedlovenosetenv</c>.
        /// </summary>
        public bool NoSetEnv
        {
            get => _noSetEnv;
            set => _noSetEnv = value;
        }

        /// <summary>
        /// <c>RLVaEnableSharedWear</c>: force wear attaches shared objects that name no attach point (in their own or
        /// their folder's name) at their default point. When false they are skipped, and the client instead adds the
        /// point to the names of shared items the user wears.
        /// </summary>
        public bool SharedWear
        {
            get => _sharedWear;
            set => _sharedWear = value;
        }

        /// <summary><c>RLVaEnableTemporaryAttachments</c>: temporary attachments may issue commands.</summary>
        public bool TemporaryAttachments
        {
            get => _temporaryAttachments;
            set => _temporaryAttachments = value;
        }
    }
}
