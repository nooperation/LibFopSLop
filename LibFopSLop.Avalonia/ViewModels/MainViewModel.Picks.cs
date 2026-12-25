using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A place to make a profile pick of. The position is in metres of the whole grid.</summary>
    public sealed record PickPlace(string Name, string Description, Guid SnapshotId, Guid ParcelId, double GlobalX, double GlobalY, double GlobalZ)
    {
        /// <summary>A pick's metres of the whole grid within their region (createLocationText, llpanelprofilepicks.cpp).</summary>
        public static double InRegion(double metres) => ((metres % 256.0) + 256.0) % 256.0;

        public static PickPlace From(LandmarkTarget target, string name, string description, Guid snapshotId, Guid parcelId) =>
            new(
                name.Length > 0 ? name : target.RegionName,
                description,
                snapshotId,
                parcelId,
                (target.GridX * 256.0) + target.LocalX,
                (target.GridY * 256.0) + target.LocalY,
                target.LocalZ);
    }

    /// <summary>"Create Pick" of a place (LLPanelPlaceInfo::createPick, llpanelplaceinfo.cpp:291-306).</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Asks for a pick's name, text and picture; the window supplies it.</summary>
        public Func<string, string, Guid, Task<PickEditResult?>>? AskPickAsync { get; set; }

        /// <summary>The parcel the avatar is on, or null before the region told, and under <c>@showloc</c>.</summary>
        public PickPlace? PickPlaceHere()
        {
            if (RlvPermits(RlvViewerFeature.LocationDetails) == false || Client?.Avatar.Location is not { } location)
            {
                return null;
            }

            var parcel = CurrentParcel;
            return new PickPlace(
                parcel?.Name is { Length: > 0 } name ? name : RegionName,
                parcel?.Description ?? string.Empty,
                parcel?.SnapshotId ?? Guid.Empty,
                Guid.Empty,
                location.GlobalX,
                location.GlobalY,
                location.GlobalZ);
        }

        /// <summary>The id of the parcel the avatar is on. Without it the pick would keep the parcel it had.</summary>
        internal async Task<Guid> ParcelIdHereAsync()
        {
            if (Client is not { } client || client.Avatar.Location is not { } location)
            {
                return Guid.Empty;
            }

            return await client.Parcels.GetRemoteParcelIdAsync(Guid.Empty, location.RegionHandle, location.Position, _sessionLifetime.Token).ConfigureAwait(true);
        }

        /// <summary>Adds the place to the picks of the user's own profile after asking for the text.</summary>
        public async Task AddPickAsync(PickPlace? place)
        {
            if (Client is not { } client || AskPickAsync is not { } ask)
            {
                return;
            }

            if (place is null)
            {
                AnnouncePick("This place cannot be made a pick now.");
                return;
            }

            if (await ask(place.Name, place.Description, place.SnapshotId).ConfigureAwait(true) is not { Name.Length: > 0 } text)
            {
                return;
            }

            try
            {
                var pick = await client.Avatar.SavePickAsync(
                    new AvatarPickDraft(text.Name, text.Description, text.SnapshotId, place.GlobalX, place.GlobalY, place.GlobalZ, ParcelId: place.ParcelId),
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("pick", "Pick created.", new { pick.PickId, pick.Name, pick.SimName, pick.PositionX, pick.PositionY, pick.PositionZ, pick.ParcelId, pick.SnapshotId });
                AnnouncePick($"{pick.Name} is in your profile's picks.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AnnouncePick($"The pick was not made: {ErrorText.Describe(exception)}");
            }
        }

        private void AnnouncePick(string text)
        {
            StatusDetail = text;
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }
    }
}
