using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>TranslationService (settings.xml).</summary>
    public enum ChatTranslationService
    {
        None,
        Google,
        Azure,
        DeepL,
    }

    /// <summary>The account the user has with a translation service. <paramref name="Language"/> is a code of <see cref="ChatTranslator.Languages"/>.</summary>
    public sealed record ChatTranslationAccount(ChatTranslationService Service, string Key, string Language, string Address = "", string Region = "")
    {
        public bool IsComplete => Service != ChatTranslationService.None && Key.Length > 0;

        // A record would print the key
        public override string ToString() => $"{Service} to {Language}";
    }

    public sealed record ChatTranslation(string Text, string DetectedLanguage);

    /// <summary>What went wrong, in words for the user.</summary>
    public sealed class ChatTranslationException(string message) : Exception(message);

    /// <summary>
    /// Translates chat with a service the user has an account with (lltranslate.cpp). Differences: the server's certificate is
    /// checked, redirects are not followed because requests hold the key, and the text goes in the body also for Google.
    /// </summary>
    public sealed class ChatTranslator : IDisposable
    {
        public const string UsualAzureAddress = "https://api.cognitive.microsofttranslator.com/";
        private const int MostCharacters = 5000;

        /// <summary>floater_translation_settings.xml, with both ways to write Chinese.</summary>
        public static readonly IReadOnlyList<(string Code, string Name)> Languages =
        [
            ("en", "English"),
            ("da", "Dansk"),
            ("de", "Deutsch"),
            ("es", "Español"),
            ("fr", "Français"),
            ("it", "Italiano"),
            ("hu", "Magyar"),
            ("nl", "Nederlands"),
            ("pl", "Polski"),
            ("pt", "Português"),
            ("ru", "Русский"),
            ("tr", "Türkçe"),
            ("uk", "Українська"),
            ("zh-Hans", "中文 (简体)"),
            ("zh-Hant", "中文 (繁體)"),
            ("ja", "日本語"),
            ("ko", "한국어"),
        ];

        private readonly HttpClient _client = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Proxy = NetworkProxy.Web,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 1 << 20,
        };

        public static string NameOf(string code) =>
            Languages.FirstOrDefault(language => IsSameLanguage(language.Code, code)).Name ?? code;

        /// <summary>"pt" and "PT-BR" are the same here, and so are both ways to write Chinese.</summary>
        public static bool IsSameLanguage(string first, string second) =>
            string.Equals(first.Split('-')[0], second.Split('-')[0], StringComparison.OrdinalIgnoreCase);

        public async Task<ChatTranslation> TranslateAsync(ChatTranslationAccount account, string text, CancellationToken token)
        {
            try
            {
                using var request = CreateRequest(account, text);
                using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
                return ReadResponse(account.Service, response.StatusCode, await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new ChatTranslationException("The translation service did not answer in time.");
            }
            catch (HttpRequestException exception)
            {
                throw new ChatTranslationException(exception.HttpRequestError == HttpRequestError.SecureConnectionError
                    ? "The translation service has no valid certificate."
                    : "The translation service could not be reached.");
            }
        }

        internal static HttpRequestMessage CreateRequest(ChatTranslationAccount account, string text)
        {
            text = text.Length > MostCharacters ? text[..MostCharacters] : text;
            Uri address;
            JsonNode body;
            switch (account.Service)
            {
                case ChatTranslationService.Google:
                    address = new Uri($"https://www.googleapis.com/language/translate/v2?key={Uri.EscapeDataString(account.Key)}");
                    body = new JsonObject
                    {
                        ["q"] = text,
                        ["target"] = account.Language switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", var code => code },
                        ["format"] = "text",
                    };
                    break;
                case ChatTranslationService.Azure:
                    address = new Uri(ReadAddress(account.Address), $"translate?api-version=3.0&to={Uri.EscapeDataString(account.Language)}");
                    body = new JsonArray(new JsonObject { ["Text"] = text });
                    break;
                case ChatTranslationService.DeepL:
                    // Keys of the free plan end like this and only work there
                    address = new Uri(account.Key.EndsWith(":fx", StringComparison.Ordinal)
                        ? "https://api-free.deepl.com/v2/translate"
                        : "https://api.deepl.com/v2/translate");
                    body = new JsonObject { ["text"] = new JsonArray(text), ["target_lang"] = account.Language.ToUpperInvariant() };
                    break;
                default:
                    throw new ChatTranslationException("No translation service is chosen.");
            }

            var request = new HttpRequestMessage(HttpMethod.Post, address)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (account.Service == ChatTranslationService.Azure)
            {
                AddHeader(request, "Ocp-Apim-Subscription-Key", account.Key);
                if (account.Region.Length > 0)
                {
                    AddHeader(request, "Ocp-Apim-Subscription-Region", account.Region);
                }
            }
            else if (account.Service == ChatTranslationService.DeepL)
            {
                AddHeader(request, "Authorization", $"DeepL-Auth-Key {account.Key}");
            }

            return request;
        }

        internal static ChatTranslation ReadResponse(ChatTranslationService service, HttpStatusCode status, string body)
        {
            JsonNode? root = null;
            try
            {
                root = JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                // Told below
            }

            if (status == HttpStatusCode.OK && service switch
                {
                    ChatTranslationService.Google => At(root, "data", "translations", 0),
                    ChatTranslationService.Azure => At(root, 0, "translations", 0),
                    _ => At(root, "translations", 0),
                } is { } found)
            {
                var translated = TextAt(found, service == ChatTranslationService.Google ? "translatedText" : "text");
                var language = service switch
                {
                    ChatTranslationService.Google => TextAt(found, "detectedSourceLanguage"),
                    ChatTranslationService.Azure => TextAt(root, 0, "detectedLanguage", "language"),
                    _ => TextAt(found, "detected_source_language"),
                };
                if (translated is not null)
                {
                    return new ChatTranslation(Clean(translated), language ?? string.Empty);
                }
            }

            var reason = Clean(TextAt(root, "error", "message") ?? TextAt(root, "message") ?? string.Empty);
            reason = reason.Length > 200 ? reason[..200] + "…" : reason;
            var what = (int)status switch
            {
                200 => "The translation service sent an answer that cannot be read.",
                401 or 403 => "The translation service does not accept the key.",
                429 => "The translation service gets too many requests.",
                456 => "The translations of your plan are used up.",
                var code => $"The translation service refused the request ({code}).",
            };
            throw new ChatTranslationException(reason.Length == 0 ? what : $"{what} It says: {reason}");
        }

        /// <summary>The address of an Azure resource. The key is only sent encrypted, except to this computer.</summary>
        internal static Uri ReadAddress(string address)
        {
            address = address.Trim();
            if (address.Length == 0)
            {
                return new Uri(UsualAzureAddress);
            }

            if (Uri.TryCreate(address.EndsWith('/') ? address : address + "/", UriKind.Absolute, out var parsed)
                && (parsed.Scheme == Uri.UriSchemeHttps || (parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback)))
            {
                return parsed;
            }

            throw new ChatTranslationException("The address of the translation service has to begin with https://.");
        }

        private static void AddHeader(HttpRequestMessage request, string name, string value)
        {
            if (value.Any(static letter => letter is < ' ' or > '~') || request.Headers.TryAddWithoutValidation(name, value) == false)
            {
                throw new ChatTranslationException("The key or region holds characters that cannot be sent.");
            }
        }

        private static JsonNode? At(JsonNode? node, params object[] path)
        {
            foreach (var step in path)
            {
                node = (node, step) switch
                {
                    (JsonObject map, string name) => map[name],
                    (JsonArray list, int index) when index < list.Count => list[index],
                    _ => null,
                };
            }

            return node;
        }

        private static string? TextAt(JsonNode? node, params object[] path) =>
            At(node, path) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        private static string Clean(string text) =>
            string.Concat(text.Where(static letter => letter == '\n' || char.IsControl(letter) == false)).Trim();

        public void Dispose() => _client.Dispose();
    }
}
