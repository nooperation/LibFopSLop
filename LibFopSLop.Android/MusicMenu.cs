using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>What can be done about the music of the place, the same in the list of places and in the menu of the 3D world.</summary>
internal static class MusicMenu
{
    public sealed record Entry(Geometry Icon, string Title, string Detail, Action Act);

    public static IEnumerable<Entry> For(PhoneMusic music)
    {
        var player = music.Player;
        var isOn = player.State is MusicState.Connecting or MusicState.Playing or MusicState.Reconnecting;
        if (isOn)
        {
            yield return new Entry(PhoneIcons.Stop, "Stop the music", music.Title, player.Stop);
        }
        else if (player.State == MusicState.Paused)
        {
            yield return new Entry(PhoneIcons.Music, "Go on with the music", player.SourceName, music.Resume);
        }

        // Another place has other music
        if (music.PlaceUrl is { Length: > 0 } url && ((isOn == false && player.State != MusicState.Paused) || player.TriedUrl != url))
        {
            yield return new Entry(PhoneIcons.Music, "Play the music here", music.PlaceName, () => _ = player.PlayParcelAsync());
        }
    }
}
