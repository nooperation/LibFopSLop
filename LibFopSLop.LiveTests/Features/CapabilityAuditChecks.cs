using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CapabilityAuditChecks
    {
        public static Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            // Capability URLs are secrets; only the granted names are reported.
            var granted = owner.Capabilities.GetGranted().OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var observerGranted = observer.Capabilities.GetGranted().Count;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "capability-audit",
                code = "GrantedCapabilitiesListed",
                count = granted.Length,
                observerCount = observerGranted,
                names = granted,
            }));
            return Task.CompletedTask;
        }
    }
}
