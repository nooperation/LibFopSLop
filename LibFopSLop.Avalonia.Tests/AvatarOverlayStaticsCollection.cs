namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Tests that change <c>WorldAvatarOverlayBuilder</c>'s process-wide debug filters (<c>BumpDebugFilters</c> clears
/// every fragment cache on its next build) or that depend on a fragment cache surviving between two builds run one
/// class at a time. Run in parallel, a bump between two builds made the cache-replay tests fail intermittently.
/// </summary>
[CollectionDefinition(Name)]
public sealed class AvatarOverlayStaticsCollection
{
    public const string Name = "Avatar overlay statics";
}
