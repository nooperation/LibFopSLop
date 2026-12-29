using System;
using System.Threading.Tasks;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The account half of the Privacy preferences (panel_preferences_privacy.xml).</summary>
    public partial class MainViewModel
    {
        /// <summary>
        /// Reads the UserInfo directory visibility and the profile's allow_publish; null when not connected. Each value
        /// is null when its read failed, so the page leaves that checkbox read-only.
        /// </summary>
        public async Task<(string? DirectoryVisibility, bool? AllowPublish)?> ReadAccountPrivacyAsync()
        {
            if (Client is not { } client || State != SessionState.Connected)
            {
                return null;
            }

            string? visibility = null;
            bool? allowPublish = null;
            try
            {
                visibility = (await client.Avatar.GetUserInfoAsync(_sessionLifetime.Token).ConfigureAwait(true)).DirectoryVisibility;
            }
            catch (Exception exception) when (exception is RegionException or InvalidOperationException or System.Net.Http.HttpRequestException)
            {
                DiagnosticsHub.Record("privacy", "UserInfo read failed.", new { error = exception.Message });
            }

            try
            {
                allowPublish = (await client.Avatar.GetProfileAsync(_selfId, _sessionLifetime.Token).ConfigureAwait(true)).AllowPublish;
            }
            catch (Exception exception) when (exception is RegionException or InvalidOperationException or System.Net.Http.HttpRequestException)
            {
                DiagnosticsHub.Record("privacy", "Profile read failed.", new { error = exception.Message });
            }

            DiagnosticsHub.Record("privacy", "Account privacy read.", new { visibility, allowPublish });
            return (string.IsNullOrEmpty(visibility) ? null : visibility, allowPublish);
        }

        /// <summary>
        /// Saves which content ratings the resident wants to see (PreferredMaturity,
        /// LLAgent::sendMaturityPreferenceToServer). Teleports and searches follow it.
        /// </summary>
        public async Task ApplyContentRatingAsync(MaturityPreference preference)
        {
            if (Client is not { } client)
            {
                return;
            }

            try
            {
                var saved = await client.Agent.SetMaturityPreferenceAsync(preference, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("privacy", "Content rating saved.", new { requested = preference.ToString(), saved = saved.ToString() });
                if (saved != preference)
                {
                    AddSystemMessage("The grid did not accept the content rating.", ChatMessageKind.Error);
                }
            }
            catch (Exception exception) when (exception is RegionException or InvalidOperationException or System.Net.Http.HttpRequestException)
            {
                AddSystemMessage($"Could not save the content rating: {ErrorText.Describe(exception)}", ChatMessageKind.Error);
            }
        }

        /// <summary>
        /// Saves the changed account settings: UserInfo POST {dir_visibility: hidden|default}
        /// (LLAgent::sendAgentUpdateUserInfo, llagent.cpp:4805-4853) and the profile's allow_publish.
        /// </summary>
        public async Task ApplyAccountPrivacyAsync(bool? hideOnline, bool? allowPublish)
        {
            if (Client is not { } client)
            {
                return;
            }

            if (hideOnline is { } hide)
            {
                try
                {
                    var saved = await client.Avatar.SetDirectoryVisibilityAsync(hide ? "hidden" : "default", _sessionLifetime.Token).ConfigureAwait(true);
                    DiagnosticsHub.Record("privacy", "Directory visibility saved.", new { hidden = hide, saved });
                    if (saved == false)
                    {
                        AddSystemMessage("The grid did not accept the online status setting.", ChatMessageKind.Error);
                    }
                }
                catch (Exception exception) when (exception is RegionException or InvalidOperationException or System.Net.Http.HttpRequestException)
                {
                    AddSystemMessage($"Could not save the online status setting: {exception.Message}", ChatMessageKind.Error);
                }
            }

            if (allowPublish is { } publish)
            {
                try
                {
                    var profile = await client.Avatar.SetAllowPublishAsync(publish, _sessionLifetime.Token).ConfigureAwait(true);
                    DiagnosticsHub.Record("privacy", "Search listing saved.", new { requested = publish, saved = profile.AllowPublish });
                }
                catch (Exception exception) when (exception is RegionException or InvalidOperationException or System.Net.Http.HttpRequestException)
                {
                    AddSystemMessage($"Could not save the search listing setting: {exception.Message}", ChatMessageKind.Error);
                }
            }
        }
    }
}
