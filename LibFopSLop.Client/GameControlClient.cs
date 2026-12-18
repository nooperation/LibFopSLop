namespace LibFopSLop.Client
{
    /// <summary>
    /// GameControlData (High 33), the game-controller state LSL scripts with PERMISSION_USE_GAME_CONTROLS read
    /// (llappviewer.cpp:1369-1426). Submit the full state whenever it may have changed; unchanged submissions cost a
    /// comparison. Changes go out at most every 1/45 s, the last state repeats after 100 ms and then four times slower
    /// each time, and nothing is sent unless the region advertises GameControlEnabled.
    /// </summary>
    public sealed class GameControlClient
    {
        private readonly SecondLifeClient _client;

        internal GameControlClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Records the state for the connected session and sends it when due. <paramref name="axes"/> are the canonical
        /// LEFTX, LEFTY, RIGHTX, RIGHTY, LEFT_TRIGGER, RIGHT_TRIGGER values; <paramref name="modeAxes"/> the semantic slots
        /// for <paramref name="mode"/> (5 avatar/mouselook/captive, 6 cursor, 7 flycam). Missing values are zero.
        /// </summary>
        public void Submit(GameControlMode mode, ReadOnlySpan<short> axes, uint buttons, ReadOnlySpan<short> modeAxes, uint modeButtons)
        {
            _client.GetConnectedSession().SubmitGameControl(mode, axes, buttons, modeAxes, modeButtons);
        }

        /// <summary>The GameControlToServer preference: when false nothing is sent, though state is still tracked.</summary>
        public bool SendEnabled
        {
            get => _client.GetConnectedSession().GameControlSendEnabled;
            set => _client.GetConnectedSession().GameControlSendEnabled = value;
        }

        /// <summary>The last recorded state, the send count and whether the current region accepts GameControlData.</summary>
        public GameControlSnapshot Snapshot => _client.GetConnectedSession().GameControlSnapshot;
    }
}
