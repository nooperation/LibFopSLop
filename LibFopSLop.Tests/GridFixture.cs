using System.Net;
using System.Xml.Linq;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    internal static class GridFixture
    {
        public static readonly Guid Agent = new("00112233-4455-6677-8899-aabbccddeeff");
        public static readonly Guid Session = new("ffeeddcc-bbaa-9988-7766-554433221100");
        public static readonly Guid SecureSession = new("5ec0e5e5-1234-4321-abcd-0123456789ab");
        public static readonly Uri Seed = new("https://example.invalid/seed");
        public static readonly IPEndPoint Simulator = new(IPAddress.Loopback, 9000);
        public const uint CircuitCode = 0x78563412;
        public const ulong RegionHandle = 0x0000040000000800;
        public static readonly Guid RegionId = new("11111111-aaaa-bbbb-cccc-222222222222");
        public static readonly Uri AppearanceService = new("https://appearance.example/");

        public static LoginData Login()
        {
            return new LoginData(Agent, Session, CircuitCode, Simulator, RegionHandle, Seed) { SecureSession = SecureSession };
        }

        public static string LoginResponse()
        {
            return Response(
                ("login", "string", "true"),
                ("agent_id", "string", Agent.ToString()),
                ("session_id", "string", Session.ToString()),
                ("secure_session_id", "string", SecureSession.ToString()),
                ("circuit_code", "int", "2018915346"),
                ("sim_ip", "string", "127.0.0.1"),
                ("sim_port", "int", "9000"),
                ("region_x", "int", "1024"),
                ("region_y", "int", "2048"),
                ("seed_capability", "string", Seed.AbsoluteUri),
                ("agent_appearance_service", "string", AppearanceService.AbsoluteUri));
        }

        public static string Response(params (string Name, string Type, string Value)[] fields)
        {
            var structure = new XElement("struct");
            foreach ((var name, var type, var value) in fields)
            {
                structure.Add(new XElement("member", new XElement("name", name), new XElement("value", new XElement(type, value))));
            }

            return new XElement("methodResponse", new XElement("params", new XElement("param", new XElement("value", structure)))).ToString();
        }

        public static HttpResponseMessage Ok(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    internal sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return respond(request, cancellationToken);
        }
    }
}
