namespace LibFopSLop.Avalonia.Services;

/// <summary>What a friend may do, as the grid counts it (LLRelationship::GRANT_*).</summary>
public static class FriendRights
{
    public const uint SeeOnline = 1;
    public const uint SeeOnMap = 2;
    public const uint EditObjects = 4;

    /// <summary>
    /// The rights after one was given or taken. Whoever may not see that somebody is online may not see them on the map
    /// either (LLFloaterProfilePermissions::onCommitSeeOnlineRights, llpanelprofile.cpp:669-691).
    /// </summary>
    public static uint Change(uint rights, uint right, bool grant)
    {
        if (grant)
        {
            return rights | right;
        }

        return right == SeeOnline ? rights & ~(SeeOnline | SeeOnMap) : rights & ~right;
    }

    /// <summary>GrantModifyRights (notifications.xml:683).</summary>
    public static string EditQuestion(string name) =>
        $"{name} will be able to change, delete or take ANY of your objects in the world, now and until you take this right back. Give it only to somebody you trust fully.\n\nAllow {name} to edit your objects?";
}
