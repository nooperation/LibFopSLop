using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A one-pixel control whose only job is to run <see cref="FrameThreadPolicy.ApplyToRenderThread"/> on the
    /// toolkit's composition thread, which the application has no other handle on: a custom draw operation is
    /// executed there whenever this pixel is composited.
    /// </summary>
    public sealed class RenderThreadPriorityHook : Control
    {
        public RenderThreadPriorityHook()
        {
            Width = 1;
            Height = 1;
            IsHitTestVisible = false;
            Focusable = false;
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            FrameThreadPolicy.Changed += OnPolicyChanged;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            FrameThreadPolicy.Changed -= OnPolicyChanged;
            base.OnDetachedFromVisualTree(e);
        }

        public override void Render(DrawingContext context)
        {
            context.Custom(new Operation(new Rect(0, 0, 1, 1)));
        }

        private void OnPolicyChanged()
        {
            Dispatcher.UIThread.Post(InvalidateVisual);
        }

        private sealed class Operation(Rect bounds) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;

            public bool HitTest(Point p) => false;

            // Never equal: a re-render must run the operation again so a policy change reaches the thread.
            public bool Equals(ICustomDrawOperation? other) => false;

            public void Dispose()
            {
            }

            public void Render(ImmediateDrawingContext context)
            {
                FrameThreadPolicy.ApplyToRenderThread();
            }
        }
    }
}
