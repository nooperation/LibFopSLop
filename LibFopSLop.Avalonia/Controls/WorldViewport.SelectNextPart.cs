using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>Build > Select Elements: the four Tools.SelectNextPart parameters.</summary>
    public enum WorldSelectNextPartMode
    {
        Next,
        Previous,
        IncludeNext,
        IncludePrevious,
    }

    /// <summary>
    /// LLToolsSelectNextPartFace (llviewermenu.cpp:6012-6170): steps the selection through a linkset's parts while
    /// editing linked parts, or through the faces of the selected prim in Select Face mode (moving to the next part
    /// when the faces run out). The include variants add to the selection instead of replacing it.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // LLSelectNode::getLastOperatedTE: the face most recently picked on the focused prim.
        private WorldFaceSelection? _lastOperatedFace;

        /// <summary>LLToolsEnableSelectNextPart (llviewermenu.cpp:5998-6007).</summary>
        public bool CanSelectNextPart => HasSelectedObject && (EditLinkedParts || FaceSelectionEnabled);

        public bool SelectNextPart(WorldSelectNextPartMode mode)
        {
            EnsureUiThread();
            var cycleFaces = FaceSelectionEnabled;
            var cycleLinked = EditLinkedParts;
            if ((cycleFaces == false && cycleLinked == false)
                || Scene is not { } scene
                || _selectedObjectId == Guid.Empty
                || scene.TryGetObject(_selectedObjectId, out var focus) == false
                || focus is null)
            {
                return false;
            }

            var forward = mode is WorldSelectNextPartMode.Next or WorldSelectNextPartMode.IncludeNext;
            var include = mode is WorldSelectNextPartMode.IncludeNext or WorldSelectNextPartMode.IncludePrevious;
            WorldSceneObject? target = null;
            var restartFaceOnPart = cycleFaces == false;
            var newFace = 0;
            if (cycleFaces)
            {
                target = focus;
                var faceCount = FaceCountOf(focus);
                var selectedFace = _lastOperatedFace is { } last && last.ObjectId == focus.Id ? last.FaceIndex : -1;
                if (forward)
                {
                    if (selectedFace < 0)
                    {
                        newFace = 0;
                    }
                    else if (selectedFace + 1 < faceCount)
                    {
                        newFace = selectedFace + 1;
                    }
                    else
                    {
                        restartFaceOnPart = true;
                    }
                }
                else if (selectedFace > faceCount)
                {
                    newFace = faceCount - 1;
                }
                else if (selectedFace - 1 >= 0)
                {
                    newFace = selectedFace - 1;
                }
                else
                {
                    restartFaceOnPart = true;
                }
            }

            var objectCount = _selectionRoots.Count;
            if (cycleLinked && objectCount > 0 && restartFaceOnPart)
            {
                var members = scene.CollectLinksetInOrder(focus.Id);
                for (var index = 0; index < members.Length; index++)
                {
                    if (_selectionRoots.ContainsKey(members[index]) == false)
                    {
                        continue;
                    }

                    if (objectCount > 1 && include == false)
                    {
                        // A multiple selection collapses to its first (forward) or last (backward) selected part.
                        scene.TryGetObject(members[index], out target);
                        if (forward)
                        {
                            break;
                        }

                        continue;
                    }

                    var step = index;
                    if (forward)
                    {
                        step++;
                        while (step < members.Length && include && _selectionRoots.ContainsKey(members[step]))
                        {
                            step++;
                        }

                        step = step >= members.Length ? 0 : step;
                    }
                    else
                    {
                        step = step == 0 ? members.Length - 1 : step - 1;
                        while (step > 0 && include && _selectionRoots.ContainsKey(members[step]))
                        {
                            step--;
                        }
                    }

                    scene.TryGetObject(members[step], out target);
                    break;
                }
            }

            if (target is null)
            {
                return false;
            }

            if (cycleFaces)
            {
                if (restartFaceOnPart)
                {
                    newFace = forward ? 0 : Math.Max(0, FaceCountOf(target) - 1);
                }

                var face = new WorldFaceSelection(target.Id, newFace);
                if (include == false || _selectedFaces.Contains(face) == false)
                {
                    SelectFace(target.Id, newFace, extend: include);
                }
            }
            else if (include == false)
            {
                SetSelectedObject(target);
            }
            else if (_selectionRoots.ContainsKey(target.Id) == false)
            {
                ToggleSelectedObject(target, pointAtOffset: null);
            }

            DiagnosticsHub.Record("select-next-part", "Selection stepped.", new
            {
                mode = mode.ToString(),
                cycleFaces,
                cycleLinked,
                target = target.Id,
                face = cycleFaces ? newFace : -1,
                selected = _selectionRoots.Count,
                faces = _selectedFaces.Count,
            });
            return true;
        }

        /// <summary>
        /// The simulator's texture-entry count for an object (ObjectProperties TextureIDs), or 0 when unknown. Live
        /// face materials are decoded for the maximum TE count until properties arrive, so they can overstate it.
        /// </summary>
        public Func<Guid, int>? FaceCountResolver { get; set; }

        /// <summary>
        /// LLViewerObject::getNumTEs: the simulator's TE count when properties are known, else the volume's face
        /// count, else the decoded face materials (one face at least).
        /// </summary>
        private int FaceCountOf(WorldSceneObject worldObject)
        {
            var resolved = FaceCountResolver?.Invoke(worldObject.Id) ?? 0;
            if (resolved <= 0)
            {
                resolved = WorldVolumeMeshBuilder.VolumeFaceCount(worldObject);
            }

            return Math.Max(1, resolved > 0 ? resolved : worldObject.FaceMaterials.Count);
        }
    }
}
