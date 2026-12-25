using Avalonia;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Build > Options selection filters (llviewermenu.cpp:8786-8842, menu_viewer.xml:1510-1556):
    /// <list type="bullet">
    /// <item>Select Only My Objects / Select Only Movable Objects gate build-tool clicks and the rectangle through
    /// LLSelectMgr::canSelectObject (llselectmgr.cpp:7846-7869) and highlightObjectOnly (:1160-1180). Right-click
    /// (pie) selection is a temporary select and ignores them (lltoolselect.cpp:87-93).</item>
    /// <item>Select Invisible Objects is the build click's pick_transparent (lltoolselect.cpp:65-68).</item>
    /// <item>Select Reflection Probes: probes are left out of every pick unless it is on, and are then picked even
    /// when transparent (llviewerwindow.cpp:4774, llspatialpartition.cpp:3735,3766).</item>
    /// <item>Select By Surrounding (RectangleSelectInclusive, default on) is passed as areVertsVisible's all_verts:
    /// on, a partly covered object must lie wholly inside the rectangle; off, touching it is enough
    /// (llglsandbox.cpp:163,221, llviewercamera.cpp:723-780).</item>
    /// </list>
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<bool> SelectOwnedOnlyProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectOwnedOnly));

        public static readonly StyledProperty<bool> SelectMovableOnlyProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectMovableOnly));

        public static readonly StyledProperty<bool> SelectCopyableOnlyProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectCopyableOnly));

        public static readonly StyledProperty<bool> SelectLockedOnlyProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectLockedOnly));

        public static readonly StyledProperty<bool> SelectInvisibleObjectsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectInvisibleObjects), defaultValue: true);

        public static readonly StyledProperty<bool> SelectReflectionProbesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(SelectReflectionProbes));

        public static readonly StyledProperty<bool> RectangleSelectInclusiveProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(RectangleSelectInclusive), defaultValue: true);

        /// <summary>
        /// True only while a build-tool selection pick runs with Select Reflection Probes on; every other pick
        /// (hover, touch, grab, pie) leaves probes out, as pickImmediate's default does.
        /// </summary>
        private bool _pickReflectionProbes;

        /// <summary>SelectOwnedOnly (persisted, default off).</summary>
        public bool SelectOwnedOnly
        {
            get => GetValue(SelectOwnedOnlyProperty);
            set => SetValue(SelectOwnedOnlyProperty, value);
        }

        /// <summary>SelectMovableOnly (persisted, default off).</summary>
        public bool SelectMovableOnly
        {
            get => GetValue(SelectMovableOnlyProperty);
            set => SetValue(SelectMovableOnlyProperty, value);
        }

        /// <summary>Only objects the agent may copy. This client's addition.</summary>
        public bool SelectCopyableOnly
        {
            get => GetValue(SelectCopyableOnlyProperty);
            set => SetValue(SelectCopyableOnlyProperty, value);
        }

        /// <summary>Only objects the agent cannot move. This client's addition.</summary>
        public bool SelectLockedOnly
        {
            get => GetValue(SelectLockedOnlyProperty);
            set => SetValue(SelectLockedOnlyProperty, value);
        }

        /// <summary>SelectInvisibleObjects (persisted, default on).</summary>
        public bool SelectInvisibleObjects
        {
            get => GetValue(SelectInvisibleObjectsProperty);
            set => SetValue(SelectInvisibleObjectsProperty, value);
        }

        /// <summary>SelectReflectionProbes (session only, default off).</summary>
        public bool SelectReflectionProbes
        {
            get => GetValue(SelectReflectionProbesProperty);
            set => SetValue(SelectReflectionProbesProperty, value);
        }

        /// <summary>RectangleSelectInclusive (persisted, default on).</summary>
        public bool RectangleSelectInclusive
        {
            get => GetValue(RectangleSelectInclusiveProperty);
            set => SetValue(RectangleSelectInclusiveProperty, value);
        }

        /// <summary>
        /// LLSelectMgr::canSelectObject's filter branch: Select Only My Objects needs permYouOwner; Select Only
        /// Movable Objects needs permMove and refuses an isPermanentEnforced object (a navmesh-permanent object in
        /// a region other than the agent's, llviewerobject.cpp:7174-7177).
        /// </summary>
        internal bool PassesSelectionFilters(WorldSceneObject worldObject)
        {
            if (SelectOwnedOnly && worldObject.Flags.HasFlag(ObjectFlags.OwnedByYou) == false)
            {
                return false;
            }

            if (SelectCopyableOnly && worldObject.Flags.HasFlag(ObjectFlags.CanCopy) == false)
            {
                return false;
            }

            if (SelectMovableOnly || SelectLockedOnly)
            {
                var permanentEnforced = worldObject.Flags.HasFlag(ObjectFlags.AffectsNavigation)
                    && ActiveRegionHandle != 0
                    && worldObject.RegionHandle != 0
                    && worldObject.RegionHandle != ActiveRegionHandle;
                var movable = worldObject.Flags.HasFlag(ObjectFlags.CanMove) && permanentEnforced == false;
                return movable ? SelectLockedOnly == false : SelectMovableOnly == false;
            }

            return true;
        }

        private static bool IsReflectionProbeObject(WorldSceneObject worldObject)
        {
            return worldObject.ReflectionProbe is not null;
        }

        private bool IsReflectionProbeId(Guid objectId)
        {
            return Scene is { } scene
                && scene.TryGetObject(objectId, out var worldObject)
                && worldObject is not null
                && IsReflectionProbeObject(worldObject);
        }
    }
}
