namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Held free-fly camera controls (LLAgentCamera::updateFlycam / lltoolfocus flycam keys):
    /// WASD move, E/C rise and sink, Alt+arrows/WASD yaw, Alt+E/C or Ctrl+Alt+W/S pitch.
    /// </summary>
    /// <summary>
    /// Analog free-fly channels in [-1, 1] (LLGameControl::FlycamChannel): dolly forward, truck left, boom up, pan left,
    /// tilt up, zoom in. They add to the held keys channel by channel, as LLAgentCamera::updateFlycam blends
    /// mFlycamKeyboardInput into the controller's inputs.
    /// </summary>
    public readonly record struct WorldFlycamAxes(float Dolly, float Truck, float Boom, float Pan, float Tilt, float Zoom)
    {
        /// <summary>
        /// LLGameControl::FLYCAM_MODIFIER_ORBIT (right shoulder by default, llgamecontrol.cpp:841): while held, Truck
        /// sweeps around a fixed focal point and Dolly changes the radius (llagentcamera.cpp:3309-3367).
        /// </summary>
        public bool Orbit { get; init; }

        /// <summary>FLYCAM_ROLL, positive clockwise; only reaches the camera while Allow Roll is on (LLFlycam::setRollRate).</summary>
        public float Roll { get; init; }

        public bool IsZero => Dolly == 0 && Truck == 0 && Boom == 0 && Pan == 0 && Tilt == 0 && Zoom == 0 && Roll == 0;
    }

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
