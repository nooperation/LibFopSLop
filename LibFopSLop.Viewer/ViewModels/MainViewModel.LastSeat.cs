using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Sitting down again where the avatar sat last, also after signing in anew.</summary>
    public sealed partial class MainViewModel
    {
        private const int LargestSeatCount = 10;

        private void RememberSeat(Guid objectId, string name)
        {
            if (_session.Client?.Regions.Current is not { } region)
            {
                return;
            }

            var seat = new LastSeat(_selfId, objectId, string.IsNullOrWhiteSpace(name) ? "the object" : name, region.RegionId, region.Name);
            if (_settings.LastSeats.Contains(seat))
            {
                return;
            }

            _settings.LastSeats.RemoveAll(other => other.AccountId == _selfId);
            _settings.LastSeats.Add(seat);
            if (_settings.LastSeats.Count > LargestSeatCount)
            {
                _settings.LastSeats.RemoveAt(0);
            }

            _settings.Save();
        }

        /// <summary>A map link to where the avatar stands. Null, with a word about it, while <c>@showloc</c> hides that.</summary>
        public string? DescribeMyLocation()
        {
            if (_session.Client is not { } client || client.Regions.Current is not { } region || client.Avatar.Location is not { } location)
            {
                return null;
            }

            if (RlvHidesLocation)
            {
                AddSystemMessage("A restriction hides where you are.", ChatMessageKind.System);
                return null;
            }

            return $"https://maps.secondlife.com/secondlife/{Uri.EscapeDataString(region.Name)}/{MathF.Round(location.Position.X):0}/{MathF.Round(location.Position.Y):0}/{MathF.Round(location.Position.Z):0}";
        }

        public void ShowLocalNotice(string text) => AddSystemMessage(text, ChatMessageKind.System);

        /// <summary>Wears again what was worn before the last change of outfit.</summary>
        public async Task UndoOutfitChangeAsync()
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            try
            {
                var undone = await client.Appearance.UndoOutfitChangeAsync(_sessionLifetime.Token).ConfigureAwait(true);
                var text = undone switch
                {
                    null => "You have not changed your outfit since you signed in.",
                    { Missing.Count: > 0 } => $"You are wearing your earlier outfit again, without what is gone or in the Trash: {string.Join(", ", undone.Missing)}.",
                    _ => "You are wearing your earlier outfit again.",
                };
                AddSystemMessage(text, ChatMessageKind.System);
                Announcer.Announce(text, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("outfit-undo", text, new { client.Appearance.RememberedOutfits, undone?.Missing });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }

        /// <summary>Sits on the nearest seat nobody is on; used again, on the next one.</summary>
        public async Task SitOnNearestSeatAsync()
        {
            if (_session.Client is not { } client || client.Regions.Current is not { } region || client.Avatar.Location is not { } location)
            {
                return;
            }

            var taken = client.Avatar.GetObserved()
                .Where(static avatar => avatar.ParentLocalId != 0)
                .Select(avatar => client.Avatar.FindSeat(avatar.Id)?.Id ?? Guid.Empty)
                .ToHashSet();
            if (NearestSeat.Find(client.Objects.GetObserved(), taken, region.Handle, location.Position) is not { } seat)
            {
                AddSystemMessage($"There is no seat within {NearestSeat.Range:0} metres: nothing you sit on with a click.", ChatMessageKind.System);
                return;
            }

            DiagnosticsHub.Record("nearest-seat", "Seat found.", seat);
            await SitOnObjectAsync(seat.Id, seat.Name).ConfigureAwait(true);
        }

        public async Task SitAgainAsync()
        {
            if (_session.Client?.Regions.Current is not { } region)
            {
                return;
            }

            if (_settings.LastSeats.Find(seat => seat.AccountId == _selfId) is not { } last)
            {
                AddSystemMessage("You have not sat on anything yet.", ChatMessageKind.System);
            }
            else if (last.RegionId != region.RegionId)
            {
                AddSystemMessage($"You last sat on {last.Name} in {RlvLocationText(last.RegionName)}. Go there first.", ChatMessageKind.System);
            }
            else
            {
                await SitOnObjectAsync(last.ObjectId, last.Name).ConfigureAwait(true);
            }
        }
    }
}
