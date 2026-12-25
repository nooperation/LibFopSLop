using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// A place refused for its content rating: says so, and offers to change the preference and to teleport again
    /// (LLFloaterMaturityDialog, handle_teleport_access_blocked and handle_special_notification, llviewermessage.cpp:4851-5050).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private bool _isAskingRating;

        private async Task HandleTeleportRatingRefusedAsync(TeleportRatingRefusedEvent refused)
        {
            var name = refused.RegionName ?? _neighborRegionNames.GetValueOrDefault(refused.DestinationHandle);
            if (name is null && refused.DestinationHandle != 0 && Client is { } client)
            {
                // The refusal does not name the region
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(2));
                    name = (await client.Map.GetRegionByHandleAsync(refused.DestinationHandle, limit.Token).ConfigureAwait(true))?.Name;
                }
                catch (Exception exception) when (exception is OperationCanceledException or MapException or InvalidOperationException)
                {
                    DiagnosticsHub.Record("content-rating", "The region's name was not found.", new { refused.DestinationHandle });
                }
            }

            await OfferRatingChangeAsync(name, refused.Rating, refused.IsOurs && Client?.Teleport.CanTryAgain == true).ConfigureAwait(true);
        }

        internal async Task OfferRatingChangeAsync(string? regionName, MaturityPreference rating, bool canTeleport)
        {
            if (Client is not { } client || _isAskingRating)
            {
                return;
            }

            var place = string.IsNullOrWhiteSpace(regionName) ? "The region" : RlvLocationText(regionName);
            var preferred = client.Agent.PreferredContentAccess;
            var text = RegionAlertText.RefusalText(place, rating, preferred, client.Agent.MaximumContentAccess);
            AddSystemMessage(text, ChatMessageKind.Error);
            Announcer.Announce(text, AnnouncementPriority.Assertive);
            var canChange = rating > preferred && rating <= client.Agent.MaximumContentAccess;
            DiagnosticsHub.Record("content-rating", "Refused for its rating.", new { rating = rating.ToString(), preferred = preferred.ToString(), canChange, canTeleport, text });
            if (canChange == false || ConfirmAsync is not { } confirm)
            {
                return;
            }

            _isAskingRating = true;
            try
            {
                var request = client.Teleport.RequestCount;
                var name = RegionAlertText.RatingName(rating);
                var question = canTeleport
                    ? $"{text}\n\nAllow {name} content from now on, and teleport there?"
                    : $"{text}\n\nAllow {name} content from now on? You can try to go there again afterwards.";
                if (await confirm($"Allow {name} content?", question).ConfigureAwait(true) == false)
                {
                    return;
                }

                await ApplyContentRatingAsync(rating).ConfigureAwait(true);
                if (client.Agent.PreferredContentAccess >= rating && canTeleport && client.Teleport.RequestCount == request && State == SessionState.Connected)
                {
                    await TryTeleportAgainAsync(client, 1).ConfigureAwait(true);
                }
            }
            finally
            {
                _isAskingRating = false;
            }
        }
    }
}
