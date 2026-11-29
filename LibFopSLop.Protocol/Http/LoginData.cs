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
        public LoginInventory? Inventory { get; init; }
        public LoginInventory? Library { get; init; }
        public ViewerBenefits? Benefits { get; init; }

        /// <summary>The login response's agent_access_max ("A", "M", "PG" or empty): the actual content access.</summary>
        public string AgentAccessMax { get; init; } = string.Empty;

        /// <summary>The login response's agent_region_access, the resident's preferred maturity ("A", "M", "PG").</summary>
        public string AgentRegionAccess { get; init; } = string.Empty;

        public override string ToString()
        {
            return nameof(LoginData);
        }
    }

    public sealed record LoginInventory(Guid RootId, IReadOnlyList<LoginInventoryFolder> Folders);

    public sealed record LoginInventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType, int Version);
}
