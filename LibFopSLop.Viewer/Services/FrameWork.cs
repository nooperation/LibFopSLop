namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A system that sets the clock rates of its processors by what each frame took.</summary>
    public interface IFrameWorkListener
    {
        /// <summary>A frame of the 3D world was prepared, on the thread that prepares them.</summary>
        /// <param name="started">A time of <see cref="System.Diagnostics.Stopwatch"/>.</param>
        /// <param name="processorMilliseconds">What the thread worked for it.</param>
        /// <param name="graphicsMilliseconds">What the graphics chip worked on a frame shortly before, 0 when that is unknown.</param>
        /// <param name="targetMilliseconds">How long a frame may take.</param>
        /// <param name="intervalMilliseconds">From one frame to the next, 0 when they follow as fast as they can.</param>
        void FramePrepared(long started, double processorMilliseconds, double graphicsMilliseconds, double targetMilliseconds, double intervalMilliseconds);

        /// <summary>Called on the thread that puts the picture into the window, each time it does, with the window's surface current.</summary>
        /// <param name="isNew">Not the same picture once more because something over it changed.</param>
        void PictureShown(bool isNew);

        /// <summary>No more frames for now: the 3D world was left or hidden.</summary>
        void FramesEnded();
    }

    /// <summary>Where the app around the viewer listens; nobody does on the desktop.</summary>
    public static class FrameWork
    {
        public static IFrameWorkListener? Listener { get; set; }
    }
}
