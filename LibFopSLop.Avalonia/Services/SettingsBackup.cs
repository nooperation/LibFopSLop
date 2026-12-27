using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Preferences as a file that can be kept or taken to another computer. The account, its password, what belongs to
    /// one computer and what could do harm in a file from somebody else stay out of it, and are left alone when a file is loaded.
    /// </summary>
    public static class SettingsBackup
    {
        private static readonly HashSet<string> s_local = new(StringComparer.Ordinal)
        {
            nameof(ViewerSettings.AccountName),
            nameof(ViewerSettings.RememberAccount),
            nameof(ViewerSettings.RememberPassword),
            nameof(ViewerSettings.ProtectedPassword),
            nameof(ViewerSettings.ConnectionPortEnabled),
            nameof(ViewerSettings.ConnectionPort),
            nameof(ViewerSettings.SocksProxyEnabled),
            nameof(ViewerSettings.SocksProxyHost),
            nameof(ViewerSettings.SocksProxyPort),
            nameof(ViewerSettings.SocksProxyUserName),
            nameof(ViewerSettings.ProtectedSocksProxyPassword),
            nameof(ViewerSettings.SocksProxyForWeb),
            nameof(ViewerSettings.SavedAccounts),
            nameof(ViewerSettings.PinnedChats),
            nameof(ViewerSettings.OpenChats),
            // Loading a file must neither delete chats nor start to save one the user keeps out
            nameof(ViewerSettings.UnsavedChats),
            nameof(ViewerSettings.KeepChatsDays),
            nameof(ViewerSettings.ChatDrafts),
            nameof(ViewerSettings.LastSeats),
            nameof(ViewerSettings.Timers),
            nameof(ViewerSettings.GroupTagLoans),
            nameof(ViewerSettings.PlaceLoans),
            nameof(ViewerSettings.LastSignedOut),
            nameof(ViewerSettings.SignedOutFlying),
            nameof(ViewerSettings.DiskCacheMegabytes),
            nameof(ViewerSettings.ProtectedMultifactorHashes),
            nameof(ViewerSettings.PathAccountName),
            nameof(ViewerSettings.StartLocation),
            nameof(ViewerSettings.RlvLoginLastLocation),
            nameof(ViewerSettings.ChatLogDirectory),
            nameof(ViewerSettings.WindowWidth),
            nameof(ViewerSettings.WindowHeight),
            nameof(ViewerSettings.WindowPlacements),
            nameof(ViewerSettings.VoiceInputAudioDevice),
            nameof(ViewerSettings.VoiceOutputAudioDevice),
            nameof(ViewerSettings.SoundOutputAudioDevice),
            nameof(ViewerSettings.ScriptIncludeFolder),
            nameof(ViewerSettings.FilmFolder),
            nameof(ViewerSettings.SnapshotFolder),
            // A file from somebody else must not name a program to run, nor where chat and the key for it are sent, nor which web pages are safe
            nameof(ViewerSettings.ExternalEditor),
            nameof(ViewerSettings.ChatTranslationService),
            nameof(ViewerSettings.ChatTranslationAddress),
            nameof(ViewerSettings.ChatTranslationRegion),
            nameof(ViewerSettings.ProtectedChatTranslationKey),
            nameof(ViewerSettings.UrlRules),
        };

        public static string Export(ViewerSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            var json = JsonSerializer.SerializeToNode(settings, ViewerSettings.SerializerOptions)!.AsObject();
            foreach (var name in s_local)
            {
                json.Remove(FileName(name));
            }

            return json.ToJsonString(ViewerSettings.SerializerOptions);
        }

        /// <summary>
        /// Puts the file's values into <paramref name="settings"/> and returns how many it held. Anything the file does not
        /// name keeps its value.
        /// </summary>
        /// <exception cref="JsonException">The text is not a settings file.</exception>
        public static int Import(string text, ViewerSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (JsonNode.Parse(text) is not JsonObject json)
            {
                throw new JsonException("The file does not hold viewer settings.");
            }

            var named = Portable().Where(property => json.ContainsKey(FileName(property.Name))).ToList();
            if (named.Count == 0)
            {
                throw new JsonException("The file does not hold viewer settings.");
            }

            var loaded = ViewerSettings.Parse(text) ?? throw new JsonException("The file does not hold viewer settings.");
            foreach (var property in named)
            {
                property.SetValue(settings, property.GetValue(loaded));
            }

            return named.Count;
        }

        private static string FileName(string property)
        {
            return ViewerSettings.SerializerOptions.PropertyNamingPolicy?.ConvertName(property) ?? property;
        }

        private static IEnumerable<PropertyInfo> Portable()
        {
            return typeof(ViewerSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(property => property.SetMethod is { IsPublic: true }
                    && property.GetCustomAttribute<JsonIgnoreAttribute>() is null
                    && s_local.Contains(property.Name) == false);
        }
    }
}
