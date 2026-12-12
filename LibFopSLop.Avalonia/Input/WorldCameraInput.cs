namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Held keyboard camera controls, mirroring the official third-person Alt bindings
    /// (app_settings/key_bindings.xml: spin_around_cw/ccw, move_forward/backward, spin_over/under,
    /// pan_left/right/up/down). The render loop applies these at the official rates.
    /// </summary>
    [Flags]
    public enum WorldCameraInput
    {
        None = 0,
        OrbitLeft = 1 << 0,
        OrbitRight = 1 << 1,
        OrbitUp = 1 << 2,
        OrbitDown = 1 << 3,
        ZoomIn = 1 << 4,
        ZoomOut = 1 << 5,
        PanLeft = 1 << 6,
        PanRight = 1 << 7,
        PanUp = 1 << 8,
        PanDown = 1 << 9,
        RollLeft = 1 << 10,
        RollRight = 1 << 11,
    }
}
