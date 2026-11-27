using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record ObjectMediaUpdatedEvent(ObjectMedia Media) : ClientEvent;

    public sealed record ObjectMediaNavigatedEvent(Guid ObjectId, int Face, string Url) : ClientEvent;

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

        public async Task NavigateObjectMediaAsync(Guid objectId, int face, string url, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            ArgumentNullException.ThrowIfNull(url);
            ValidateMediaUrl(url);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            try
            {
                await WithCapabilityRefreshAsync(context, async (grants, ct) =>
                {
                    await http.NavigateObjectMediaAsync(grants, objectId, face, url, ct).ConfigureAwait(false);
                    return true;
                }, linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new ObjectMediaException("ObjectMediaNavigateNotGranted");
            }
            catch (GridException error) when (error.Code == GridErrorCode.ObjectMediaRejected)
            {
                throw new ObjectMediaException("ObjectMediaNavigateRejected");
            }

            _events.TryWrite(new ObjectMediaNavigatedEvent(objectId, face, url));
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
