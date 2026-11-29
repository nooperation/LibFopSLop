using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public enum ProfileImageKind
    {
        SecondLife,
        FirstLife,
    }

    internal sealed partial class ClientSession
    {
        private const string ProfileImageCapability = "UploadAgentProfileImage";
        private const int MaximumProfileImageAttempts = 3;
        private const int MaximumProfileImageBytes = 1024 * 1024;
        private static readonly byte[] Jp2Signature = [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
        private static readonly byte[] J2kCodestreamSignature = [0xFF, 0x4F, 0xFF, 0x51];

        public Task<ResidentProfile> UploadResidentProfileImageAsync(ReadOnlyMemory<byte> jpeg2000, ProfileImageKind kind, CancellationToken token)
        {
            var field = ImageField(kind);
            var agentId = _login!.Agent;
            return RunProfileImageMutationAsync(field, agentId, async regionToken =>
            {
                ValidateProfileImage(jpeg2000);
                var assetId = await UploadProfileImageAssetAsync(jpeg2000, field, regionToken).ConfigureAwait(false);
                return await WaitForResidentProfileAsync(agentId, profile => ReadResidentProfileImage(profile, field) == assetId, regionToken).ConfigureAwait(false);
            }, token);
        }

        public Task<ResidentProfile> SetResidentProfileImageAsync(Guid assetId, ProfileImageKind kind, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            var field = ImageField(kind);
            return UpdateResidentProfileAsync(_login!.Agent, field, new LlsdXml.Scalar<Guid>(assetId),
                profile => ReadResidentProfileImage(profile, field) == assetId, token);
        }

        public Task<ResidentProfile> RemoveResidentProfileImageAsync(ProfileImageKind kind, CancellationToken token)
        {
            var field = ImageField(kind);
            return UpdateResidentProfileAsync(_login!.Agent, field, new LlsdXml.Scalar<Guid>(Guid.Empty),
                profile => ReadResidentProfileImage(profile, field) is null, token);
        }

        private async Task<ResidentProfile> RunProfileImageMutationAsync(ResidentProfileField field, Guid agentId,
            Func<CancellationToken, Task<ResidentProfile>> action, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _profileEdits.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                return await action(regionStop.Token).ConfigureAwait(false);
            }
            catch (ProfileImageUploadException error)
            {
                ReportResidentProfileFailure(field, agentId, error.Code);
                throw;
            }
            catch (ResidentProfileException error)
            {
                ReportResidentProfileFailure(field, agentId, error.Code);
                throw;
            }
            catch (GridException error)
            {
                ReportResidentProfileFailure(field, agentId, error.Code.ToString());
                throw;
            }
            catch (OperationCanceledException) when (regionStop.IsCancellationRequested == true)
            {
                ReportResidentProfileFailure(field, agentId, "Canceled");
                throw;
            }
            finally
            {
                _profileEdits.Release();
            }
        }

        private async Task<Guid> UploadProfileImageAssetAsync(ReadOnlyMemory<byte> image, ResidentProfileField field, CancellationToken token)
        {
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                // The uploaded bytes replace the named profile field; the viewer sends the field name as the value.
                ["profile-image-asset"] = new LlsdXml.Scalar<string>(FieldName(field)),
            });
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
            string? lastDetail = null;
            for (var attempt = 1; attempt <= MaximumProfileImageAttempts; attempt++)
            {
                var issued = await RequestProfileImageUploaderAsync(body, token).ConfigureAwait(false);
                var uploaded = await http.PostBinaryWithRedirectsAsync(issued, image, "application/jp2", 5, token).ConfigureAwait(false);
                if (uploaded.Status is < 200 or > 299)
                {
                    lastDetail = "HTTP " + uploaded.Status;
                    if (attempt < MaximumProfileImageAttempts)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                        continue;
                    }

                    break;
                }

                var (complete, assetId, message) = ReadProfileImageUpload(uploaded);
                if (complete == true)
                {
                    return assetId;
                }

                lastDetail = message;
                if (attempt < MaximumProfileImageAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                }
            }

            throw new ProfileImageUploadException("ProfileImageUploadFailed", lastDetail);
        }

        private async Task<Uri> RequestProfileImageUploaderAsync(byte[] body, CancellationToken token)
        {
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            CapabilityResponse issued;
            try
            {
                issued = await http.PostCapabilityWithRedirectsAsync(GetRegionContext().Grants, ProfileImageCapability, body,
                    LlsdXml.MediaType, 5, token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new ProfileImageUploadException("ProfileImageCapabilityNotGranted");
            }

            if (issued.Status is < 200 or > 299)
            {
                throw new ProfileImageUploadException("ProfileImageUploaderRejected", "HTTP " + issued.Status);
            }

            LlsdXml.Value document;
            try
            {
                document = issued.ReadLlsdXml();
            }
            catch (GridException error)
            {
                throw new ProfileImageUploadException("ProfileImageResponseInvalid", error.Code.ToString());
            }

            if (document is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("uploader") is not LlsdXml.Scalar<string> uploader
                || Uri.TryCreate(uploader.Data, UriKind.Absolute, out var endpoint) == false
                || endpoint.Scheme != Uri.UriSchemeHttps
                || endpoint.UserInfo.Length != 0
                || endpoint.Fragment.Length != 0)
            {
                throw new ProfileImageUploadException("ProfileImageUploaderInvalid");
            }

            return endpoint;
        }

        private static (bool Complete, Guid AssetId, string? Detail) ReadProfileImageUpload(CapabilityResponse response)
        {
            LlsdXml.Value document;
            try
            {
                document = response.ReadLlsdXml();
            }
            catch (GridException)
            {
                return (false, Guid.Empty, "ProfileImageResponseInvalid");
            }

            if (document is not LlsdXml.Map map)
            {
                return (false, Guid.Empty, "ProfileImageResponseInvalid");
            }

            var state = map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> value ? value.Data : null;
            var message = map.Entries.GetValueOrDefault("message") is LlsdXml.Scalar<string> detail ? detail.Data : null;
            var assetId = map.Entries.GetValueOrDefault("new_asset") switch
            {
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true && parsed != Guid.Empty => parsed,
                _ => Guid.Empty,
            };
            if (state != "complete" || assetId == Guid.Empty)
            {
                return (false, Guid.Empty, message ?? $"state={state ?? "missing"}");
            }

            return (true, assetId, null);
        }

        private static void ValidateProfileImage(ReadOnlyMemory<byte> image)
        {
            if (image.IsEmpty == true)
            {
                throw new ProfileImageUploadException("ProfileImageEmpty");
            }

            if (image.Length > MaximumProfileImageBytes)
            {
                throw new ProfileImageUploadException("ProfileImageTooLarge");
            }

            var span = image.Span;
            var container = span.Length >= Jp2Signature.Length && span[..Jp2Signature.Length].SequenceEqual(Jp2Signature);
            var codestream = span.Length >= J2kCodestreamSignature.Length && span[..J2kCodestreamSignature.Length].SequenceEqual(J2kCodestreamSignature);
            if (container == false && codestream == false)
            {
                throw new ProfileImageUploadException("ProfileImageNotJpeg2000");
            }
        }

        private static ResidentProfileField ImageField(ProfileImageKind kind)
        {
            return kind switch
            {
                ProfileImageKind.SecondLife => ResidentProfileField.SecondLifeImage,
                ProfileImageKind.FirstLife => ResidentProfileField.FirstLifeImage,
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }

        private static Guid? ReadResidentProfileImage(ResidentProfile profile, ResidentProfileField field)
        {
            return field switch
            {
                ResidentProfileField.SecondLifeImage => profile.ImageId,
                ResidentProfileField.FirstLifeImage => profile.FirstLifeImageId,
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }
    }
}
