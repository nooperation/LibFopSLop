namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The cursor state LLAgentCamera::updateLookAt reads each frame: the position over the world view (0..1 from the
    /// top-left), when it last moved (Stopwatch ticks, 0 before any move) and whether it is over the view at all.
    /// </summary>
    public readonly record struct WorldLookAtPointer(float X, float Y, long LastMoveTimestamp, bool Inside);
}
