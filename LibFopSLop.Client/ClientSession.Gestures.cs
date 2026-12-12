namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Mirrors a gesture playback event into the session's event stream for observers and tests.</summary>
        internal void PublishGestureEvent(ClientEvent clientEvent)
        {
            _events.TryWrite(clientEvent);
        }
    }
}
