namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Held free-fly camera controls (LLAgentCamera::updateFlycam / lltoolfocus flycam keys):
    /// WASD move, E/C rise and sink, Alt+arrows/WASD yaw, Alt+E/C or Ctrl+Alt+W/S pitch.
    /// </summary>
    [Flags]
    public enum WorldFlycamInput
    {
        None = 0,
        Forward = 1 << 0,
        Backward = 1 << 1,
        Left = 1 << 2,
        Right = 1 << 3,
        Up = 1 << 4,
        Down = 1 << 5,
        YawLeft = 1 << 6,
        YawRight = 1 << 7,
        PitchUp = 1 << 8,
        PitchDown = 1 << 9,
    }
}
