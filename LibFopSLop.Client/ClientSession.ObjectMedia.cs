using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record ObjectMediaUpdatedEvent(ObjectMedia Media) : ClientEvent;

    public sealed record ObjectMediaNavigatedEvent(Guid ObjectId, int Face, string Url) : ClientEvent;

    /// <summary>Reports a navigate request the region denied or that failed in transport, where the viewer bounces the face.</summary>
    public sealed record ObjectMediaNavigateFailedEvent(
        Guid ObjectId,
        int Face,
        string Url,
        ObjectMediaNavigateOutcome Outcome,
        int? ErrorCode,
        string? ErrorMessage) : ClientEvent;

    public sealed class ObjectMediaException : Exception
    {
        public ObjectMediaException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        public async Task<ObjectMedia> GetObjectMediaAsync(Guid objectId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            EnsureMediaRegion(objectId);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            ObjectMedia media;
            try
            {
                media = await WithCapabilityRefreshAsync(context, (grants, ct) => http.GetObjectMediaAsync(grants, objectId, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new ObjectMediaException("ObjectMediaNotGranted");
            }
            catch (GridException error) when (error.Code == GridErrorCode.ObjectMediaRejected)
            {
                throw new ObjectMediaException("ObjectMediaRejected");
            }
            catch (GridException)
            {
                throw new ObjectMediaException("ObjectMediaResponseInvalid");
            }

            _events.TryWrite(new ObjectMediaUpdatedEvent(media));
            return media;
        }

        /// <summary>Replaces every face's media entry, then confirms the stored values through a fresh read.</summary>
        public async Task<ObjectMedia> SetObjectMediaAsync(Guid objectId, IReadOnlyList<ObjectMediaEntry> faces, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(faces);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (faces.Count is 0 or > 256)
            {
                throw new ObjectMediaException("ObjectMediaFaceCountInvalid");
            }

            foreach (var face in faces)
            {
                ValidateMediaEntry(face);
            }

            EnsureMediaRegion(objectId);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            await WithCapabilityRefreshAsync(context, async (grants, ct) =>
            {
                await http.UpdateObjectMediaAsync(grants, objectId, faces, ct).ConfigureAwait(false);
                return true;
            }, linked.Token).ConfigureAwait(false);
            var readback = await GetObjectMediaAsync(objectId, linked.Token).ConfigureAwait(false);
            if (readback.Faces.Count < faces.Count)
            {
                throw new ObjectMediaException("ObjectMediaReadbackLostFaces");
            }

            for (var index = 0; index < faces.Count; index++)
            {
                if (readback.Faces[index].HomeUrl != faces[index].HomeUrl
                    || readback.Faces[index].AutoPlay != faces[index].AutoPlay
                    || readback.Faces[index].AutoLoop != faces[index].AutoLoop
                    || readback.Faces[index].WhitelistEnable != faces[index].WhitelistEnable
                    || readback.Faces[index].Whitelist.SequenceEqual(faces[index].Whitelist) == false)
                {
                    throw new ObjectMediaException("ObjectMediaReadbackMismatch");
                }
            }

            return readback;
        }

        /// <summary>
        /// Navigates one media face and reports the region's answer. A denial or transport failure returns
        /// <see cref="ObjectMediaNavigateOutcome.Bounced"/> and publishes <see cref="ObjectMediaNavigateFailedEvent"/>,
        /// as the viewer restores the face instead of treating the send as success.
        /// </summary>
        public async Task<ObjectMediaNavigateResult> NavigateObjectMediaAsync(Guid objectId, int face, string url, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            ArgumentNullException.ThrowIfNull(url);
            ValidateMediaUrl(url);
            EnsureMediaRegion(objectId);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            ObjectMediaNavigateResult result;
            try
            {
                result = await WithCapabilityRefreshAsync(context, (grants, ct) =>
                    http.NavigateObjectMediaAsync(grants, objectId, face, url, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new ObjectMediaException("ObjectMediaNavigateNotGranted");
            }

            if (result.Outcome == ObjectMediaNavigateOutcome.Accepted)
            {
                _events.TryWrite(new ObjectMediaNavigatedEvent(objectId, face, url));
            }
            else
            {
                _events.TryWrite(new ObjectMediaNavigateFailedEvent(objectId, face, url, result.Outcome, result.ErrorCode, result.ErrorMessage));
            }

            return result;
        }

        /// <summary>
        /// The viewer resolves ObjectMedia from the object's own region. Neighbour circuits carry no capability
        /// grant in this client, so an object in another region is reported instead of sending to the wrong one.
        /// </summary>
        private void EnsureMediaRegion(Guid objectId)
        {
            if (Objects.TryGetRegionHandle(objectId, out var regionHandle) == true
                && _login is { } login
                && regionHandle != 0
                && regionHandle != login.RegionHandle)
            {
                throw new ObjectMediaException("ObjectMediaRegionCapabilitiesUnavailable");
            }
        }

        private static void ValidateMediaEntry(ObjectMediaEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry.Whitelist);
            if (string.IsNullOrEmpty(entry.HomeUrl) == false)
            {
                ValidateMediaUrl(entry.HomeUrl);
            }

            if (string.IsNullOrEmpty(entry.CurrentUrl) == false)
            {
                ValidateMediaUrl(entry.CurrentUrl);
            }

            if (entry.HomeUrl.Length > 1024)
            {
                throw new ObjectMediaException("ObjectMediaHomeUrlTooLong");
            }

            if (entry.Whitelist.Count > 64)
            {
                throw new ObjectMediaException("ObjectMediaWhitelistTooLarge");
            }

            if (entry.WidthPixels is < 0 or > 2048 || entry.HeightPixels is < 0 or > 2048)
            {
                throw new ObjectMediaException("ObjectMediaSizeInvalid");
            }
        }

        private static void ValidateMediaUrl(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) == false
                || parsed.Scheme is not ("http" or "https")
                || url.Length > 1024)
            {
                throw new ObjectMediaException("ObjectMediaUrlInvalid");
            }
        }
    }
}
