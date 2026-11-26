namespace LibFopSLop.Client
{
    public sealed class AvatarClient
    {
        private readonly SecondLifeClient _client;

        internal AvatarClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        public Guid Id => GetConnectedSession().AgentId;
    }
}
