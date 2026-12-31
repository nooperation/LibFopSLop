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

        /// <summary>A pick of a profile. One without the name of its region gets the one of its parcel.</summary>
        internal static async Task<AvatarPick> LoadPickAsync(SecondLifeClient client, Guid owner, Guid id, CancellationToken token)
        {
            var pick = await client.Avatar.GetPickAsync(owner, id, token).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(pick.SimName) == false || pick.ParcelId == Guid.Empty)
            {
                return pick;
            }

            try
            {
                var parcel = await client.Parcels.RequestParcelInfoAsync(pick.ParcelId, token).ConfigureAwait(true);
                return string.IsNullOrWhiteSpace(parcel.SimName) ? pick : pick with { SimName = parcel.SimName };
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                return pick;
            }
        }

        /// <summary>A pick of the user was made or changed; without a name it is gone.</summary>
        internal event Action<Guid, string?>? OwnPickChanged;

        /// <summary>Whether the account may have one more (LLAgentPicksInfo::isPickLimitReached, llagentpicksinfo.cpp:119).</summary>
        internal bool HasRoomForPick(int picks) =>
            State == SessionState.Connected && Client is { } client && (client.Uploads.Benefits?.PicksLimit is not { } limit || picks < limit);

        /// <summary>Makes a pick, or changes the one of the id. Returns what went wrong; nothing when it is saved.</summary>
        internal async Task<string> SaveOwnPickAsync(AvatarPickDraft draft, Guid? id = null)
        {
            if (Client is not { } client)
            {
                return "You are not signed in.";
            }

            try
            {
                var pick = await client.Avatar.SavePickAsync(draft, id, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("pick", id is null ? "Pick created." : "Pick changed.", new { pick.PickId, pick.Name, pick.SimName, pick.PositionX, pick.PositionY, pick.PositionZ, pick.ParcelId, pick.SnapshotId });
                if (pick.Name != draft.Name)
                {
                    return "It was not saved. Try again later.";
                }

                OwnPickChanged?.Invoke(pick.PickId, pick.Name);
                return string.Empty;
            }
            catch (OperationCanceledException)
            {
                return "It was not saved: you were signed out.";
            }
            catch (Exception exception)
            {
                return $"It was not saved: {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>
        /// Gone from the lists at once: the grid tells nothing about a pick that is deleted, so being sure takes until the
        /// question for it runs out. It comes back when it is still there.
        /// </summary>
        internal async Task DeleteOwnPickAsync(Guid id, string name)
        {
            if (Client is not { } client)
            {
                return;
            }

            OwnPickChanged?.Invoke(id, null);
            try
            {
                await client.Avatar.DeletePickAsync(id, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("pick", "Pick deleted.", new { PickId = id, Name = name });
            }
            catch (OperationCanceledException)
            {
                // Signed out
            }
            catch (Exception)
            {
                OwnPickChanged?.Invoke(id, name);
                Announcer.Announce($"{name} could not be deleted.", AnnouncementPriority.Assertive);
            }
        }

        private void AnnouncePick(string text)
        {
            StatusDetail = text;
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }
    }
}
