using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Going to a classified ad's place, from a profile, the search or a link.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Opens the window of one ad; the main window supplies it. The flag says it came from the search.</summary>
        public Func<Guid, bool, Task>? ShowClassifiedAsync { get; set; }

        public Task TeleportToClassifiedAsync(AvatarClassified classified, bool fromSearch)
        {
            CountClassifiedClick(classified, "teleport", fromSearch);
            return TeleportToRegionPointAsync(classified.SimName, PickPlace.InRegion(classified.PositionX), PickPlace.InRegion(classified.PositionY), classified.PositionZ);
        }

        public void ShowClassifiedOnMap(AvatarClassified classified, bool fromSearch)
        {
            CountClassifiedClick(classified, "map", fromSearch);
            RequestMapFocus(ClassifiedPlace.Target(classified));
        }

        /// <summary>Counts for the one who placed the ad, as in the official viewer (sendClickMessage, llpanelprofileclassifieds.cpp:1189-1215).</summary>
        public void CountClassifiedClick(AvatarClassified classified, string kind, bool fromSearch)
        {
            if (Client is { } client)
            {
                _ = CountClassifiedClickAsync(client, classified, kind, fromSearch);
            }
        }

        private async Task CountClassifiedClickAsync(SecondLifeClient client, AvatarClassified classified, string kind, bool fromSearch)
        {
            try
            {
                await client.Avatar.TrackClassifiedClickAsync(
                    kind,
                    fromSearch,
                    classified.ClassifiedId,
                    classified.ParcelId,
                    (classified.PositionX, classified.PositionY, classified.PositionZ),
                    classified.SimName,
                    _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("classified", "The click was not counted.", new { classified.ClassifiedId, kind, error = ErrorText.Describe(exception) });
            }
        }
    }
}
