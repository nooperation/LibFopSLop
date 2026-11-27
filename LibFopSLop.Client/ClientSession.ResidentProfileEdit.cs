using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class ResidentProfileException : Exception
    {
        public ResidentProfileException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public enum ResidentProfileField
    {
        SecondLifeDescription,
        FirstLifeDescription,
        Notes,
        HideAge,
        AllowPublish,
    }

    public sealed record ResidentProfileUpdateUnconfirmedEvent(string Code) : ClientEvent
    {
        public ResidentProfileField Field { get; init; }
        public Guid AgentId { get; init; }
    }

    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _profileEdits = new(1, 1);

        public Task<ResidentProfile> SetResidentAboutAsync(string text, CancellationToken token)
        {
            return SetResidentProfileTextAsync(_login!.Agent, text, ResidentProfileField.SecondLifeDescription, token);
        }

        public Task<ResidentProfile> SetResidentFirstLifeAboutAsync(string text, CancellationToken token)
        {
            return SetResidentProfileTextAsync(_login!.Agent, text, ResidentProfileField.FirstLifeDescription, token);
        }

        public Task<ResidentProfile> SetResidentNotesAsync(Guid agentId, string text, CancellationToken token)
        {
            return SetResidentProfileTextAsync(agentId, text, ResidentProfileField.Notes, token);
        }

        private Task<ResidentProfile> SetResidentProfileTextAsync(Guid agentId, string text, ResidentProfileField field, CancellationToken token)
        {
            bool Matches(ResidentProfile profile)
            {
                var actual = field switch
                {
                    ResidentProfileField.SecondLifeDescription => profile.About,
                    ResidentProfileField.FirstLifeDescription => profile.FirstLifeAbout,
                    ResidentProfileField.Notes => profile.Notes,
                    _ => throw new ArgumentOutOfRangeException(nameof(field)),
                };
                return actual == text;
            }

            return UpdateResidentProfileAsync(agentId, field, new LlsdXml.Scalar<string>(text), Matches, token);
        }

        public Task<ResidentProfile> SetResidentProfileSettingAsync(ResidentProfileField field, bool value, CancellationToken token)
        {
            bool Matches(ResidentProfile profile)
            {
                return ReadResidentProfileSetting(profile, field) == value;
            }

            return UpdateResidentProfileAsync(_login!.Agent, field, new LlsdXml.Scalar<bool>(value), Matches, token);
        }

        private static bool? ReadResidentProfileSetting(ResidentProfile profile, ResidentProfileField field)
        {
            return field switch
            {
                ResidentProfileField.HideAge => profile.HideAge,
                ResidentProfileField.AllowPublish => profile.AllowPublish,
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }

        private async Task<ResidentProfile> UpdateResidentProfileAsync(Guid agentId, ResidentProfileField field, LlsdXml.Value value, Func<ResidentProfile, bool> matches, CancellationToken token)
        {
            var fieldName = field switch
            {
                ResidentProfileField.SecondLifeDescription => "sl_about_text",
                ResidentProfileField.FirstLifeDescription => "fl_about_text",
                ResidentProfileField.Notes => "notes",
                ResidentProfileField.HideAge => "hide_age",
                ResidentProfileField.AllowPublish => "allow_publish",
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _profileEdits.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                var baseline = await GetResidentProfileAsync(agentId, regionStop.Token).ConfigureAwait(false);
                if ((field is ResidentProfileField.HideAge or ResidentProfileField.AllowPublish)
                    && ReadResidentProfileSetting(baseline, field) is null)
                {
                    throw new ResidentProfileException("ResidentProfileSettingUnavailable");
                }

                var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    [fieldName] = value,
                });
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(metadata));
                await SendCapabilityAsync("AgentProfile", HttpMethod.Put, regionStop.Token, body, LlsdXml.MediaType, agentId.ToString("D")).ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    while (true)
                    {
                        var profile = await GetResidentProfileAsync(agentId, stop.Token).ConfigureAwait(false);
                        if (matches(profile) == true)
                        {
                            return profile;
                        }

                        await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new ResidentProfileException("ResidentProfileReadbackTimeout");
                }
            }
            catch (ResidentProfileException error)
            {
                _events.TryWrite(new ResidentProfileUpdateUnconfirmedEvent(error.Code) { Field = field, AgentId = agentId });
                throw;
            }
            catch (GridException error)
            {
                _events.TryWrite(new ResidentProfileUpdateUnconfirmedEvent(error.Code.ToString()) { Field = field, AgentId = agentId });
                throw;
            }
            catch (OperationCanceledException) when (regionStop.IsCancellationRequested == true)
            {
                _events.TryWrite(new ResidentProfileUpdateUnconfirmedEvent("Canceled") { Field = field, AgentId = agentId });
                throw;
            }
            finally
            {
                _profileEdits.Release();
            }
        }
    }
}
