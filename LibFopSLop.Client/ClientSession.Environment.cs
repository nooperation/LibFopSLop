using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record EnvironmentSettingsReceivedEvent(EnvironmentSettings Settings) : ClientEvent;

    /// <summary>An experience or script pushed an environment change; the notation payload is kept unparsed.</summary>
    public sealed record EnvironmentPushReceivedEvent(Guid ExperienceId, string ObjectName, string ParcelName, IReadOnlyList<string> Parameters) : ClientEvent;

    public sealed class EnvironmentException : Exception
    {
        public EnvironmentException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        public async Task<EnvironmentSettings> GetRegionEnvironmentAsync(CancellationToken token)
        {
            return await GetEnvironmentAsync(null, token).ConfigureAwait(false);
        }

        public async Task<EnvironmentSettings> GetParcelEnvironmentAsync(int parcelId, CancellationToken token)
        {
            if (parcelId < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelId));
            }

            return await GetEnvironmentAsync(parcelId, token).ConfigureAwait(false);
        }

        private async Task<EnvironmentSettings> GetEnvironmentAsync(int? parcelId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            LlsdXml.Value document;
            try
            {
                document = await WithCapabilityRefreshAsync(context, (grants, ct) => http.GetEnvironmentAsync(grants, parcelId, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new EnvironmentException("ExtEnvironmentNotGranted");
            }
            catch (GridException)
            {
                throw new EnvironmentException("ExtEnvironmentRefused");
            }

            var settings = EnvironmentSettings.Read(document);
            _events.TryWrite(new EnvironmentSettingsReceivedEvent(settings));
            return settings;
        }

        private void ObserveGenericMessage(Packet packet)
        {
            if (SimMessages.TryReadGenericMessage(packet.Body, out var message) == false || message.AgentId != AgentId)
            {
                return;
            }

            if (string.Equals(message.Method, "emptymutelist", StringComparison.Ordinal) == true)
            {
                ApplyEmptyServerMuteList();
                return;
            }

            // PushExpEnvironment is the only generic method the viewer dispatches into environment state.
            if (string.Equals(message.Method, "PushExpEnvironment", StringComparison.Ordinal) == false)
            {
                return;
            }

            var objectName = message.Parameters.Count > 1 ? message.Parameters[1] : string.Empty;
            var parcelName = message.Parameters.Count > 2 ? message.Parameters[2] : string.Empty;
            _events.TryWrite(new EnvironmentPushReceivedEvent(message.Invoice, objectName, parcelName, message.Parameters));
        }
    }
}
