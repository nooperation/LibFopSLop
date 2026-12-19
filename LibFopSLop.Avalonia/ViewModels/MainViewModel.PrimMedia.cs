using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The media face a click focused, with its entry once loaded (LLViewerMediaFocus without a browser).</summary>
    public sealed record PrimMediaFocus(Guid ObjectId, int Face, string ObjectName, ObjectMediaEntry? Entry, string Status)
    {
        /// <summary>The URL the face shows: its current URL, else its home URL (LLViewerMediaImpl navigates home first).</summary>
        public string Url => Entry is null ? string.Empty : Entry.CurrentUrl.Length > 0 ? Entry.CurrentUrl : Entry.HomeUrl;

        public bool HasUrl => Url.Length > 0;

        public string Text => Entry is null
            ? $"{ObjectName}, face {Face}: {Status}"
            : HasUrl ? $"{ObjectName}, face {Face}: {Url}" : $"{ObjectName}, face {Face}: media without a URL";
    }

    /// <summary>
    /// MP1 without a browser engine: media-on-a-prim faces keep their own texture, but a click on one is the media click
    /// (LLToolPie::handleMediaClick, lltoolpie.cpp:1641-1700, runs before click actions and never touches the object). The
    /// click focuses the face and shows its URL with open/copy controls in place of LLPanelPrimMediaControls. Entries come
    /// from the ObjectMedia capability, cached per object and refetched when the object's media version (MediaURL) changes.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<Guid, (string? Version, ObjectMedia Media)> _primMediaCache = [];
        private PrimMediaFocus? _focusedMedia;
        private int _primMediaRequest;

        public PrimMediaFocus? FocusedMedia
        {
            get => _focusedMedia;
            private set
            {
                if (_focusedMedia == value)
                {
                    return;
                }

                _focusedMedia = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasFocusedMedia));
            }
        }

        public bool HasFocusedMedia => _focusedMedia is not null;

        /// <summary>Official MediaOnAPrimUI (default on): off leaves media faces to the ordinary click path.</summary>
        public bool MediaOnAPrimUI
        {
            get => _settings.MediaOnAPrimUI;
            set
            {
                if (_settings.MediaOnAPrimUI == value)
                {
                    return;
                }

                _settings.MediaOnAPrimUI = value;
                _settings.Save();
                OnPropertyChanged();
                if (value == false)
                {
                    ClearMediaFocus();
                }
            }
        }

        /// <summary>
        /// The viewport's media hook: true when the picked face has media, which focuses it and consumes the click. Any
        /// other pick (or an empty one, <paramref name="objectId"/> empty) clears the focus and returns false.
        /// </summary>
        internal bool HandleMediaFaceClick(Guid objectId, int face)
        {
            if (objectId == Guid.Empty || face < 0 || _settings.MediaOnAPrimUI == false || FaceHasMedia(objectId, face, out var version) == false)
            {
                ClearMediaFocus();
                return false;
            }

            var name = ResolveObjectDisplayName(objectId);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "Object";
            }

            var request = ++_primMediaRequest;
            if (_primMediaCache.TryGetValue(objectId, out var cached) && cached.Version == version)
            {
                FocusedMedia = new PrimMediaFocus(objectId, face, name, EntryFor(cached.Media, face), string.Empty);
            }
            else
            {
                FocusedMedia = new PrimMediaFocus(objectId, face, name, null, "loading media…");
                _ = LoadPrimMediaAsync(objectId, face, name, version, request);
            }

            DiagnosticsHub.Record("prim-media", "Media face focused.", new { objectId, face, cached = FocusedMedia?.Entry is not null, url = FocusedMedia?.Url });
            return true;
        }

        public void ClearMediaFocus()
        {
            if (_focusedMedia is null)
            {
                return;
            }

            _primMediaRequest++;
            FocusedMedia = null;
        }

        /// <summary>The face's TE media flag (TEM_MEDIA_FLAG); <paramref name="version"/> is the object's MediaURL version string.</summary>
        private bool FaceHasMedia(Guid objectId, int face, out string? version)
        {
            version = null;
            if (_session.Client is not { } client
                || client.Objects.TryGetObservedById(objectId, out var observed) == false
                || observed.TextureEntry is not { Length: > 0 } textureEntry)
            {
                return false;
            }

            version = observed.MediaUrl;
            var faces = ObjectSurfaceCodec.DecodeTextureEntry(textureEntry, face + 1);
            return face < faces.Count && faces[face].Media;
        }

        private static ObjectMediaEntry? EntryFor(ObjectMedia media, int face) =>
            face < media.Faces.Count && media.Faces[face].HasMedia ? media.Faces[face] : null;

        /// <summary>LLMediaEntry's defaults for new media (llmediaentry.cpp:80-98): standard controls, everyone may interact and control.</summary>
        public static ObjectMediaEntry NewMediaEntry(string url) => new()
        {
            HomeUrl = url,
            CurrentUrl = url,
            PermsInteract = 7,
            PermsControl = 7,
        };

        /// <summary>The object's media entries (Object Edit window), or null when the capability refused.</summary>
        public async Task<ObjectMedia?> LoadObjectMediaAsync(Guid objectId)
        {
            if (_session.Client is not { } client || objectId == Guid.Empty)
            {
                return null;
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var media = await client.Objects.GetMediaAsync(objectId, timeout.Token);
                _primMediaCache[objectId] = (client.Objects.TryGetObservedById(objectId, out var observed) ? observed.MediaUrl : null, media);
                return media;
            }
            catch (Exception error) when (error is ObjectMediaException or GridException or InvalidOperationException or OperationCanceledException or HttpRequestException)
            {
                DiagnosticsHub.Record("prim-media", "Media read failed.", new { objectId, error = error is ObjectMediaException media ? media.Code : error.Message });
                return null;
            }
        }

        /// <summary>
        /// Sets one face's media entry (or removes it with <see cref="ObjectMediaEntry.None"/>) and sends the whole array as
        /// the viewer does: one element per TE, faces without media left undefined (llmediadataclient.cpp:895-915). The face
        /// count is the larger of the current answer and the rendered face count.
        /// </summary>
        public async Task<(bool Success, string Error, ObjectMedia? Media)> ApplyObjectMediaFaceAsync(Guid objectId, int face, ObjectMediaEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (_session.Client is not { } client || objectId == Guid.Empty || face is < -1 or > 255)
            {
                return (false, "Not connected or no face.", null);
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var current = await client.Objects.GetMediaAsync(objectId, timeout.Token);
                // Face -1 sets every face (diagnostics fixture setup).
                var faceCount = Math.Max(current.Faces.Count, face + 1);
                if (RenderScene.TryGetObject(objectId, out var sceneObject) && sceneObject is not null)
                {
                    faceCount = Math.Max(faceCount, sceneObject.FaceMaterials.Count);
                }

                var faces = new ObjectMediaEntry[faceCount];
                for (var index = 0; index < faceCount; index++)
                {
                    faces[index] = index < current.Faces.Count ? current.Faces[index] : ObjectMediaEntry.None;
                }

                if (face < 0)
                {
                    Array.Fill(faces, entry);
                }
                else
                {
                    faces[face] = entry;
                }

                var media = await client.Objects.SetMediaAsync(objectId, faces, timeout.Token);
                _primMediaCache.Remove(objectId);
                DiagnosticsHub.Record("prim-media", "Media face updated.", new
                {
                    objectId,
                    face,
                    hasMedia = entry.HasMedia,
                    entry.HomeUrl,
                    entry.CurrentUrl,
                    version = media.Version,
                });
                return (true, string.Empty, media);
            }
            catch (Exception error) when (error is ObjectMediaException or GridException or InvalidOperationException or OperationCanceledException or HttpRequestException)
            {
                var code = error is ObjectMediaException media ? media.Code : error.Message;
                DiagnosticsHub.Record("prim-media", "Media face update failed.", new { objectId, face, error = code });
                return (false, code, null);
            }
        }

        private async Task LoadPrimMediaAsync(Guid objectId, int face, string name, string? version, int request)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var media = await client.Objects.GetMediaAsync(objectId, timeout.Token);
                _primMediaCache[objectId] = (version, media);
                if (request == _primMediaRequest)
                {
                    FocusedMedia = new PrimMediaFocus(objectId, face, name, EntryFor(media, face), "no media entry for this face");
                }

                DiagnosticsHub.Record("prim-media", "Media entry loaded.", new { objectId, face, media.Version, faces = media.Faces.Count, url = FocusedMedia?.Url });
            }
            catch (Exception error) when (error is ObjectMediaException or GridException or InvalidOperationException or OperationCanceledException or HttpRequestException)
            {
                if (request == _primMediaRequest)
                {
                    FocusedMedia = new PrimMediaFocus(objectId, face, name, null, "could not load media (" + (error is ObjectMediaException media ? media.Code : error.Message) + ")");
                }
            }
        }
    }
}
