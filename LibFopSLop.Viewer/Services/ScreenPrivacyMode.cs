namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Which windows other programs cannot take pictures of.</summary>
    public enum ScreenPrivacyMode
    {
        Off,

        /// <summary>All but the main window: chats of their own, the inventory, profiles and so on.</summary>
        OtherWindows,

        AllWindows,
    }
}
