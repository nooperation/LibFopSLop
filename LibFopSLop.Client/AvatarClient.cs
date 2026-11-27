using System.Text;
using System.Xml;

namespace LibFopSLop.Client
{
    public sealed class AvatarClient
    {
        public const int MaximumProfileDescriptionBytes = 65000;
        public const int MaximumResidentNotesBytes = 65530;
        private readonly SecondLifeClient _client;

        internal AvatarClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        public Guid Id => GetConnectedSession().AgentId;

        public Task<ResidentProfile> GetProfileAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetResidentProfileAsync(agentId, cancellationToken);
        }

        /// <summary>Changes only the logged-in avatar's Second Life description and confirms exact profile readback.</summary>
        public Task<ResidentProfile> SetAboutAsync(string text, CancellationToken cancellationToken = default)
        {
            ValidateProfileText(text, MaximumProfileDescriptionBytes);
            return GetConnectedSession().SetResidentAboutAsync(text, cancellationToken);
        }

        /// <summary>Changes only the logged-in avatar's first-life description and confirms exact profile readback.</summary>
        public Task<ResidentProfile> SetFirstLifeAboutAsync(string text, CancellationToken cancellationToken = default)
        {
            ValidateProfileText(text, MaximumProfileDescriptionBytes);
            return GetConnectedSession().SetResidentFirstLifeAboutAsync(text, cancellationToken);
        }

        /// <summary>Changes this account's private notes about a resident, not that resident's public profile.</summary>
        public Task<ResidentProfile> SetNotesAsync(Guid agentId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            ValidateProfileText(text, MaximumResidentNotesBytes);
            return GetConnectedSession().SetResidentNotesAsync(agentId, text, cancellationToken);
        }

        public Task<ResidentProfile> SetHideAgeAsync(bool hideAge, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetResidentProfileSettingAsync(ResidentProfileField.HideAge, hideAge, cancellationToken);
        }

        public Task<ResidentProfile> SetAllowPublishAsync(bool allowPublish, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetResidentProfileSettingAsync(ResidentProfileField.AllowPublish, allowPublish, cancellationToken);
        }

        private static void ValidateProfileText(string text, int maximumBytes)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.Any(character => char.IsControl(character) == true && character is not ('\r' or '\n' or '\t')) == true)
            {
                throw new ArgumentException("Use profile text without unsupported control characters.", nameof(text));
            }

            try
            {
                XmlConvert.VerifyXmlChars(text);
                var bytes = new UTF8Encoding(false, true).GetByteCount(text);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, maximumBytes, nameof(text));
            }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Use valid Unicode for profile text.", nameof(text), error);
            }
            catch (XmlException error)
            {
                throw new ArgumentException("Use profile text compatible with LLSD XML.", nameof(text), error);
            }
        }
    }
}
