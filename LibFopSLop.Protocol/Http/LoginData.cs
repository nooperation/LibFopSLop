using System.Net;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>Login credentials for the initial UDP circuit, not proof of region entry.</summary>
    public sealed class LoginData
    {
        public LoginData(Guid agent, Guid session, uint circuitCode, IPEndPoint simulator, ulong regionHandle, Uri seed)
        {
            ArgumentNullException.ThrowIfNull(simulator);
            ArgumentNullException.ThrowIfNull(seed);

            Agent = agent;
            Session = session;
            CircuitCode = circuitCode;
            Simulator = simulator;
            RegionHandle = regionHandle;
            Seed = seed;
        }

        public Guid Agent { get; }
        public Guid Session { get; }
        public uint CircuitCode { get; }
        public IPEndPoint Simulator { get; }
        public ulong RegionHandle { get; }
        public Uri Seed { get; }

        public override string ToString()
        {
            return nameof(LoginData);
        }
    }
}