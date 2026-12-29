using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Avatar display exceptions window support (AV1).</summary>
    public sealed partial class MainViewModel
    {
        public event EventHandler? AvatarRenderSettingsRequested;

        public void RequestAvatarRenderSettings()
        {
            AvatarRenderSettingsRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>floater_avatar_render_settings.xml av_never_render / av_always_render.</summary>
        public static string AvatarRenderExceptionLabel(WorldAvatarRenderMode mode) => mode switch
        {
            WorldAvatarRenderMode.NeverRender => "Never",
            WorldAvatarRenderMode.AlwaysRender => "Always",
            _ => string.Empty,
        };

        /// <summary>AvatarPickerSearch matches as (id, "Display Name (username)") pairs, the complete-name form.</summary>
        public async Task<IReadOnlyList<(Guid Id, string Name)>> SearchResidentsForPickerAsync(string query, CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var result = await client.Names.SearchAsync(query, token).ConfigureAwait(true);
            return result.Matches
                .Where(match => match.AgentId != Guid.Empty)
                .Select(match => (match.AgentId, CompleteResidentName(match.DisplayName, match.Username)))
                .ToArray();
        }

        private static string CompleteResidentName(string displayName, string username)
        {
            if (string.IsNullOrWhiteSpace(displayName) || string.Equals(displayName, username, StringComparison.OrdinalIgnoreCase))
            {
                return username;
            }

            return string.IsNullOrWhiteSpace(username) ? displayName : $"{displayName} ({username})";
        }
    }
}
