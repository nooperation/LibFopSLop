using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia;

/// <summary>
/// The world is a new picture with every frame, and everything that lies over it is composed again with it. The boxes in the
/// corner are outlines, arrows and text that hardly ever change, so each keeps a finished picture of itself.
/// </summary>
public partial class MainWindow
{
    private bool _overlaysAreCached;

    /// <summary>Diagnostics (<c>overlayCache</c>): false draws them the usual way, for a comparison.</summary>
    internal int SetOverlayCache(bool isEnabled)
    {
        _overlaysAreCached = isEnabled;
        var count = 0;
        foreach (var overlay in FindCacheableOverlays())
        {
            overlay.CacheMode = isEnabled ? new BitmapCache { SnapsToDevicePixels = true } : null;
            count++;
        }

        return count;
    }

    internal bool OverlaysAreCached => _overlaysAreCached;

    private IEnumerable<Control> FindCacheableOverlays()
    {
        if (WorldViewport.Parent is not Panel panel)
        {
            yield break;
        }

        foreach (var child in panel.Children)
        {
            if (IsCacheableOverlay(child))
            {
                yield return child;
            }
        }
    }

    /// <summary>Small things only: a cover over the whole view would keep a picture as large as the window.</summary>
    internal static bool IsCacheableOverlay(Control child)
    {
        return child is not (Controls.WorldViewport or PictureGuides or Canvas or ItemsControl { Name: "WorldChatLineView" })
            && child.HorizontalAlignment != HorizontalAlignment.Stretch
            && child.VerticalAlignment != VerticalAlignment.Stretch;
    }
}
