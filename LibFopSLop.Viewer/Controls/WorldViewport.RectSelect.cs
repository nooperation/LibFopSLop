using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Build-mode screen-space rectangle selection, ported from the official Select tool
    /// (LLToolCompInspect -> LLToolSelectRect in indra/newview/lltoolcomp.cpp, lltoolselectrect.cpp and
    /// llglsandbox.cpp). The inspect tool selects on release and turns every left drag that leaves the
    /// 5 px slop into a rectangle: a plain drag replaces the selection, Shift adds, and Ctrl subtracts
    /// already-selected objects. The overlay is a yellow outline with a 10% fill, red while
    /// subtracting, and candidates are shown with the official light-blue highlight silhouette.
    /// </summary>
    public partial class WorldViewport
    {
        private bool _rectSelectTracking;
        private bool _rectSelectEngaged;
        private Point _rectSelectStart;
        private Point _rectSelectCurrent;
        private KeyModifiers _rectSelectStartModifiers;
        private KeyModifiers _rectSelectModifiers;
        private bool _rectSelectSubtract;
        private long _rectSelectLastHighlightTimestamp;
        private string? _lastRectangleSelectionCommit;
        private readonly Dictionary<Guid, WorldSceneObject> _rectSelectCandidates = [];
        private readonly Dictionary<Guid, WorldSceneObject> _rectSelectHighlightRoots = [];
        private readonly HashSet<Guid> _rectSelectNextHighlightIds = [];
        private HashSet<Guid> _rectSelectHighlightFamilySet = [];
        private long _rectSelectHighlightFamilyHash;

        // One solid-colour 2D program shared by the fill and the outline. Positions are already in NDC.
        private uint _rectSelectOverlayProgram;
        private uint _rectSelectOverlayVertexArray;
        private uint _rectSelectOverlayVertexBuffer;
        private int _rectSelectOverlayColorLocation = -1;
        // Six fill vertices and eight outline vertices, two floats each.
        private readonly float[] _rectSelectOverlayVertices = new float[14 * 2];

        private static readonly Vector4 RectangleSelectionColor = new(1f, 1f, 0f, 1f);
        private static readonly Vector4 RectangleSelectionSubtractColor = new(1f, 0f, 0f, 1f);

        /// <summary>Diagnostics: a build-mode left press is tracking for a rectangle.</summary>
        internal bool RectangleSelectionActive => _rectSelectTracking;

        /// <summary>Diagnostics: the drag left the 5 px slop and is highlighting candidates.</summary>
        internal bool RectangleSelectionEngaged => _rectSelectEngaged;

        /// <summary>Diagnostics: linkset roots whose prims intersect the drag rectangle.</summary>
        internal int RectangleSelectionCandidateCount => _rectSelectCandidates.Count;

        /// <summary>Diagnostics: candidate root ids, sorted for stable output.</summary>
        internal IReadOnlyList<Guid> RectangleSelectionCandidateIds => _rectSelectCandidates.Keys.Order().ToArray();

        /// <summary>Diagnostics: roots drawn with the highlight silhouette (new ones, or selected ones under Ctrl).</summary>
        internal int RectangleSelectionHighlightCount => _rectSelectHighlightRoots.Count;

        /// <summary>Diagnostics: highlighted root ids, sorted for stable output.</summary>
        internal IReadOnlyList<Guid> RectangleSelectionHighlightIds => _rectSelectHighlightRoots.Keys.Order().ToArray();

        /// <summary>Diagnostics: the drag is subtracting from the selection (Ctrl without Shift).</summary>
        internal bool RectangleSelectionSubtract => _rectSelectSubtract;

        /// <summary>Diagnostics: summary of the last commit, e.g. "add: 3 roots (2 new)".</summary>
        internal string? LastRectangleSelectionCommit => _lastRectangleSelectionCommit;

        /// <summary>Diagnostics: the drag rectangle in viewport pixels; zero size when inactive.</summary>
        internal (double X, double Y, double Width, double Height) CaptureRectangleSelectionBounds()
        {
            if (_rectSelectTracking == false)
            {
                return (0, 0, 0, 0);
            }

            var left = Math.Min(_rectSelectStart.X, _rectSelectCurrent.X);
            var top = Math.Min(_rectSelectStart.Y, _rectSelectCurrent.Y);
            return (left, top, Math.Abs(_rectSelectCurrent.X - _rectSelectStart.X), Math.Abs(_rectSelectCurrent.Y - _rectSelectStart.Y));
        }

        private static bool IsRectangleSelectionSubtract(KeyModifiers modifiers)
        {
            // LLToolSelectRect::handleMouseUp compares the release mask exactly with MASK_CONTROL;
            // Ctrl+Shift therefore stays additive and only bare Ctrl subtracts.
            return (modifiers & KeyModifiers.Control) != 0 && (modifiers & KeyModifiers.Shift) == 0;
        }

        /// <summary>
        /// Starts tracking a build-mode select press. The official inspect tool picks immediately but
        /// commits a click selection on release (LLToolSelectRect::handleMouseDown/handleMouseUp), so no
        /// selection changes here; a drag past the slop will run the rectangle instead.
        /// </summary>
        private void BeginRectangleSelection(Point position, KeyModifiers modifiers)
        {
            CancelRectangleSelection();
            _lastRectangleSelectionCommit = null;
            _rectSelectTracking = true;
            _rectSelectEngaged = false;
            _rectSelectStart = position;
            _rectSelectCurrent = position;
            _rectSelectStartModifiers = modifiers;
            _rectSelectModifiers = modifiers;
            _rectSelectSubtract = IsRectangleSelectionSubtract(modifiers);
            // LLToolSelectRect::handleHover keeps UI_CURSOR_ARROW for the whole drag.
            Cursor = new Cursor(StandardCursorType.Arrow);
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Feeds a move to the tracked press. Returns true while the press owns the pointer, so the
        /// hover cursor, manipulator hover and camera steering stay out of the gesture.
        /// </summary>
        private bool UpdateRectangleSelection(Point position, KeyModifiers modifiers)
        {
            if (_rectSelectTracking == false)
            {
                return false;
            }

            var previousModifiers = _rectSelectModifiers;
            _rectSelectCurrent = position;
            _rectSelectModifiers = modifiers;
            var subtract = IsRectangleSelectionSubtract(modifiers);
            var start = new Vector2((float)_rectSelectStart.X, (float)_rectSelectStart.Y);
            var current = new Vector2((float)position.X, (float)position.Y);
            if (_rectSelectEngaged == false)
            {
                if (WorldRectangleSelection.OutsideSlop(start, current) == false)
                {
                    return true;
                }

                _rectSelectEngaged = true;
                if ((modifiers & (KeyModifiers.Shift | KeyModifiers.Control)) == 0)
                {
                    // LLToolSelectRect::handleHover: a plain drag starts a fresh selection before the
                    // rectangle highlight is built.
                    ClearSelection("rect-select-start");
                }

                DiagnosticsHub.Record("pointer", "Rectangle selection started.", new
                {
                    startX = _rectSelectStart.X,
                    startY = _rectSelectStart.Y,
                    x = position.X,
                    y = position.Y,
                    subtract,
                });
            }

            _rectSelectSubtract = subtract;
            UpdateRectangleSelectionHighlight(force: previousModifiers != modifiers);
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>
        /// Ends the tracked press. An engaged drag commits the highlighted roots (add, or remove under
        /// Ctrl); a drag inside the slop falls back to the official release-time click selection.
        /// </summary>
        private void EndRectangleSelection(Point position, KeyModifiers modifiers)
        {
            if (_rectSelectTracking == false)
            {
                return;
            }

            var engaged = _rectSelectEngaged;
            var start = _rectSelectStart;
            var startModifiers = _rectSelectStartModifiers;
            _rectSelectCurrent = position;
            _rectSelectModifiers = modifiers;
            if (engaged)
            {
                UpdateRectangleSelectionHighlight(force: true);
                CommitRectangleSelection(IsRectangleSelectionSubtract(modifiers));
            }
            else
            {
                CancelRectangleSelection();
                if (ManipulatorEnabled && _mouselookMode == false && _flycamMode == false && Scene is not null)
                {
                    // LLToolSelect::handleMouseUp -> handleObjectSelection: the click selects (or
                    // toggles with Shift/Ctrl) on release, using the press-time mask.
                    SelectObjectAt(start, startModifiers);
                    _lastRectangleSelectionCommit = $"click: {_selectionRoots.Count} root(s)";
                    UpdateManipulatorHover(start);
                    RequestNextFrameRendering();
                }
            }
        }

        private void CommitRectangleSelection(bool subtract)
        {
            var candidates = _rectSelectCandidates.Values
                .OrderBy(candidate => candidate.Id)
                .ToArray();
            if (subtract)
            {
                var removed = 0;
                foreach (var candidate in candidates)
                {
                    if (_selectionRoots.Remove(candidate.Id))
                    {
                        removed++;
                    }
                }

                if (removed > 0)
                {
                    if (_selectionRoots.Count == 0)
                    {
                        ClearSelection("rect-deselect");
                    }
                    else
                    {
                        var focusRoot = _selectedObject is { } focused ? ResolveSelectionTarget(focused) : null;
                        if (focusRoot is null || _selectionRoots.ContainsKey(focusRoot.Id) == false)
                        {
                            CommitSelection(_selectionRoots.Values.OrderBy(root => root.Id).First(), contextSelection: false, pointAtOffset: null);
                        }
                        else
                        {
                            RefreshSelectionAfterSetChange();
                        }
                    }
                }

                _lastRectangleSelectionCommit = $"subtract: {candidates.Length} intersecting, {removed} removed";
            }
            else
            {
                var hadSelection = _selectionRoots.Count > 0;
                var added = 0;
                WorldSceneObject? firstAdded = null;
                foreach (var candidate in candidates)
                {
                    if (_selectionRoots.ContainsKey(candidate.Id))
                    {
                        // LLSelectMgr::selectHighlightedObjects skips objects that are already selected.
                        continue;
                    }

                    _selectionRoots[candidate.Id] = candidate;
                    firstAdded ??= candidate;
                    added++;
                }

                if (added > 0)
                {
                    if (hadSelection == false)
                    {
                        CommitSelection(firstAdded!, contextSelection: false, pointAtOffset: null);
                    }
                    else
                    {
                        RefreshSelectionAfterSetChange();
                    }
                }

                _lastRectangleSelectionCommit = $"add: {candidates.Length} intersecting, {added} added";
            }

            DiagnosticsHub.Record("pointer", "Rectangle selection committed.", new
            {
                subtract,
                candidates = candidates.Length,
                candidateIds = candidates.Select(candidate => candidate.Id).ToArray(),
                selectedRoots = _selectionRoots.Count,
                selectedRootIds = SelectedRootIds,
                commit = _lastRectangleSelectionCommit,
            });
            CancelRectangleSelection();
        }

        /// <summary>
        /// Recomputes the candidate roots and their highlight silhouettes. Updates are throttled to
        /// 30 Hz while the pointer moves; the release forces a final pass so the commit matches the
        /// drawn rectangle.
        /// </summary>
        private void UpdateRectangleSelectionHighlight(bool force)
        {
            var now = Stopwatch.GetTimestamp();
            if (force == false
                && _rectSelectLastHighlightTimestamp != 0
                && Stopwatch.GetElapsedTime(_rectSelectLastHighlightTimestamp, now).TotalMilliseconds < 33)
            {
                return;
            }

            _rectSelectLastHighlightTimestamp = now;
            _rectSelectCandidates.Clear();
            if (Scene is not { } scene
                || Camera is not { } camera
                || Bounds.Width <= 0.5
                || Bounds.Height <= 0.5)
            {
                ClearRectangleSelectionHighlight();
                return;
            }

            var width = (float)Bounds.Width;
            var height = (float)Bounds.Height;
            if (width <= 0f || height <= 0f)
            {
                ClearRectangleSelectionHighlight();
                return;
            }

            var pose = camera.CapturePose();
            var viewProjection = CreateViewProjection(
                pose,
                width / height,
                MathF.Max(_lastDrawDistance + 64f, 256f),
                _currentFieldOfView);
            var agent = scene.CaptureSelfAvatarPresentation().Pose?.Position ?? pose.Eye;
            var maximumDistanceSquared = WorldRectangleSelection.MaximumSelectDistanceMeters
                * WorldRectangleSelection.MaximumSelectDistanceMeters;
            var start = new Vector2((float)_rectSelectStart.X, (float)_rectSelectStart.Y);
            var current = new Vector2((float)_rectSelectCurrent.X, (float)_rectSelectCurrent.Y);
            var sceneObjects = scene.Capture(includeAttachmentState: false).Objects;
            // RectangleSelectInclusive is passed as areVertsVisible's all_verts (llglsandbox.cpp:163,221): on (the
            // default, "Select By Surrounding") a partly covered object needs every vertex inside the rectangle.
            var surround = RectangleSelectInclusive;
            foreach (var worldObject in sceneObjects)
            {
                if (worldObject.Id == Guid.Empty
                    || worldObject.Shape == WorldPrimitiveShape.Avatar
                    // The official grow pass skips attachments and non-volume objects
                    // (llglsandbox.cpp:166-178). Reflection probes are not filtered here: the
                    // SelectReflectionProbes setting only gates picks, not the rectangle cull.
                    || IsAttachmentObject(worldObject))
                {
                    continue;
                }

                if (scene.TryGetRenderTransform(worldObject.Id, out var sceneTransform) == false)
                {
                    continue;
                }

                if (Vector3.DistanceSquared(sceneTransform.Translation, agent) > maximumDistanceSquared)
                {
                    // LimitSelectDistance default (128 m, settings.xml).
                    continue;
                }

                var renderTransform = SecondLifeCoordinates.ToRenderSpaceTransform(sceneTransform);
                if (WorldRectangleSelection.IntersectsBox(renderTransform, viewProjection, width, height, start, current, requireAllCorners: surround) == false)
                {
                    continue;
                }

                var root = EditLinkedParts ? worldObject : ResolveSelectionRoot(worldObject);
                if (root is null
                    || root.Shape == WorldPrimitiveShape.Avatar
                    // highlightObjectOnly drops objects the owned/movable filters refuse (llselectmgr.cpp:1173-1178).
                    || PassesSelectionFilters(root) == false)
                {
                    continue;
                }

                _rectSelectCandidates[root.Id] = root;
            }

            _rectSelectSubtract = IsRectangleSelectionSubtract(_rectSelectModifiers);
            var nextHighlightIds = _rectSelectNextHighlightIds;
            nextHighlightIds.Clear();
            foreach (var candidate in _rectSelectCandidates)
            {
                // Add: only new roots get the highlight colour (already-selected ones already show the
                // yellow selection). Subtract: only selected roots are subtractable and turn red.
                var selected = _selectionRoots.ContainsKey(candidate.Key);
                if (_rectSelectSubtract ? selected : !selected)
                {
                    nextHighlightIds.Add(candidate.Key);
                }
            }

            var family = nextHighlightIds.Count == 0
                ? Array.Empty<Guid>()
                : EditLinkedParts
                    ? nextHighlightIds.Order().ToArray()
                    : WorldSelectionGeometry.CollectFamilies(sceneObjects, nextHighlightIds);
            var familyHash = WorldSelectionGeometry.ComputeFamilyHash(family);
            var changed = familyHash != _rectSelectHighlightFamilyHash
                || nextHighlightIds.Count != _rectSelectHighlightRoots.Count;
            if (changed == false)
            {
                foreach (var id in nextHighlightIds)
                {
                    if (_rectSelectHighlightRoots.ContainsKey(id) == false)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (changed)
            {
                _rectSelectHighlightRoots.Clear();
                foreach (var id in nextHighlightIds)
                {
                    if (_rectSelectCandidates.TryGetValue(id, out var root))
                    {
                        _rectSelectHighlightRoots[id] = root;
                    }
                }

                _rectSelectHighlightFamilySet = new HashSet<Guid>(family);
                _rectSelectHighlightFamilyHash = familyHash;
                // Only a changed highlight set invalidates the cached silhouette extraction; moving the
                // rectangle across the same prims must not rescan the whole region every 33 ms.
                _rectHighlightLayer.Reset();
            }
        }

        private void ClearRectangleSelectionHighlight()
        {
            _rectSelectHighlightRoots.Clear();
            _rectSelectHighlightFamilySet.Clear();
            _rectSelectHighlightFamilyHash = 0;
            _rectHighlightLayer.Reset();
        }

        /// <summary>Cancels an in-flight rectangle without committing or changing the selection.</summary>
        private void CancelRectangleSelection()
        {
            var wasTracking = _rectSelectTracking;
            _rectSelectTracking = false;
            _rectSelectEngaged = false;
            _rectSelectSubtract = false;
            _rectSelectLastHighlightTimestamp = 0;
            _rectSelectCandidates.Clear();
            ClearRectangleSelectionHighlight();
            if (wasTracking)
            {
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Diagnostics: runs a build-mode rectangle drag without OS pointer events. Real mouse motion
        /// can overwrite an injected drag's position, so agent verification pins both corners here.
        /// With <paramref name="commit"/> false the rectangle stays up for a screenshot or a later
        /// release; the default commits immediately.
        /// </summary>
        public void InjectRectangleSelection(
            double startX,
            double startY,
            double endX,
            double endY,
            KeyModifiers modifiers = KeyModifiers.None,
            bool commit = true)
        {
            EnsureUiThread();
            if (ManipulatorEnabled == false)
            {
                // The official rectangle belongs to the inspect/edit toolset; refusing keeps the
                // diagnostics honest about the same gate real input uses.
                return;
            }

            BeginRectangleSelection(new Point(startX, startY), modifiers);
            UpdateRectangleSelection(new Point(endX, endY), modifiers);
            if (commit)
            {
                EndRectangleSelection(new Point(endX, endY), modifiers);
            }

            RequestNextFrameRendering();
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetRectangleSelectionShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec2 aPosition;
                void main()
                {
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            const string ModernFragment = """
                uniform vec4 uColor;
                out vec4 outputColor;
                void main()
                {
                    outputColor = uColor;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec2 aPosition;
                void main()
                {
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                uniform vec4 uColor;
                void main()
                {
                    gl_FragColor = uColor;
                }
                """;

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            return shaderSources;
        }

        private void CreateRectangleSelectionResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetRectangleSelectionShaderSources(profileType))
            {
                try
                {
                    _rectSelectOverlayProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_rectSelectOverlayProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Rectangle selection shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _rectSelectOverlayColorLocation = api.GetUniformLocation(_rectSelectOverlayProgram, "uColor");
            api.GenVertexArrays(1, out _rectSelectOverlayVertexArray);
            api.BindVertexArray(_rectSelectOverlayVertexArray);
            api.GenBuffers(1, out _rectSelectOverlayVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _rectSelectOverlayVertexBuffer);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 2, OpenGlApi.Float, false, 2 * sizeof(float), IntPtr.Zero);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteRectangleSelectionResources(OpenGlApi api)
        {
            if (_rectSelectOverlayProgram != 0)
            {
                api.DeleteProgram(_rectSelectOverlayProgram);
                _rectSelectOverlayProgram = 0;
            }

            if (_rectSelectOverlayVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _rectSelectOverlayVertexBuffer);
                _rectSelectOverlayVertexBuffer = 0;
            }

            if (_rectSelectOverlayVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _rectSelectOverlayVertexArray);
                _rectSelectOverlayVertexArray = 0;
            }

            _rectSelectTracking = false;
            _rectSelectEngaged = false;
            _rectSelectCandidates.Clear();
            ClearRectangleSelectionHighlight();
        }

        /// <summary>
        /// Draws the drag rectangle over the finished frame, in the UI/HUD stage after the name tags.
        /// The official draws a 1 px outline and a 10% fill in the UI pass
        /// (LLToolSelectRect::draw, indra/newview/lltoolselectrect.cpp:159-198).
        /// </summary>
        private void DrawRectangleSelectionOverlay(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if (_rectSelectOverlayProgram == 0
                || _rectSelectEngaged == false
                || pixelWidth <= 0
                || pixelHeight <= 0
                || Bounds.Width <= 0.5
                || Bounds.Height <= 0.5)
            {
                return;
            }

            var scaleX = pixelWidth / Bounds.Width;
            var scaleY = pixelHeight / Bounds.Height;
            var left = (float)(Math.Min(_rectSelectStart.X, _rectSelectCurrent.X) * scaleX);
            var right = (float)(Math.Max(_rectSelectStart.X, _rectSelectCurrent.X) * scaleX);
            var top = (float)(Math.Min(_rectSelectStart.Y, _rectSelectCurrent.Y) * scaleY);
            var bottom = (float)(Math.Max(_rectSelectStart.Y, _rectSelectCurrent.Y) * scaleY);
            left = Math.Clamp(left, 0f, pixelWidth);
            right = Math.Clamp(right, 0f, pixelWidth);
            top = Math.Clamp(top, 0f, pixelHeight);
            bottom = Math.Clamp(bottom, 0f, pixelHeight);
            if (right - left < 0.5f && bottom - top < 0.5f)
            {
                return;
            }

            var x0 = left / pixelWidth * 2f - 1f;
            var x1 = right / pixelWidth * 2f - 1f;
            var y0 = 1f - top / pixelHeight * 2f;
            var y1 = 1f - bottom / pixelHeight * 2f;
            var offset = 0;
            AddOverlayVertex(x0, y0);
            AddOverlayVertex(x1, y0);
            AddOverlayVertex(x1, y1);
            AddOverlayVertex(x0, y0);
            AddOverlayVertex(x1, y1);
            AddOverlayVertex(x0, y1);
            AddOverlayVertex(x0, y0);
            AddOverlayVertex(x1, y0);
            AddOverlayVertex(x1, y0);
            AddOverlayVertex(x1, y1);
            AddOverlayVertex(x1, y1);
            AddOverlayVertex(x0, y1);
            AddOverlayVertex(x0, y1);
            AddOverlayVertex(x0, y0);

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            api.UseProgram(_rectSelectOverlayProgram);
            api.BindVertexArray(_rectSelectOverlayVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _rectSelectOverlayVertexBuffer);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(_rectSelectOverlayVertices, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.BufferData(
                    OpenGlApi.ArrayBuffer,
                    new IntPtr(offset * sizeof(float)),
                    handle.AddrOfPinnedObject(),
                    OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            var color = _rectSelectSubtract ? RectangleSelectionSubtractColor : RectangleSelectionColor;
            // The fill reuses the outline colour at LLToolSelectRect::draw's 0.1 alpha.
            api.Uniform4f(_rectSelectOverlayColorLocation, color.X, color.Y, color.Z, 0.1f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 6);
            api.Uniform4f(_rectSelectOverlayColorLocation, color.X, color.Y, color.Z, color.W);
            api.DrawArrays(OpenGlApi.Lines, 6, 8);

            SetCullFace(api, true);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);

            void AddOverlayVertex(float x, float y)
            {
                _rectSelectOverlayVertices[offset++] = x;
                _rectSelectOverlayVertices[offset++] = y;
            }
        }
    }
}
