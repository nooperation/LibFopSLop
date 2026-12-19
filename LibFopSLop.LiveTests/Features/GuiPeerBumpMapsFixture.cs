using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// O6 visual check: the peer account rezzes a row of white 1 m cubes, one per legacy bump code 1-17 (brightness,
    /// darkness and the std_bump.ini set), holds them while a viewer logged in as the first account looks at them, then
    /// deletes them. Run it where rezzing is allowed (Sandbox Island).
    /// </summary>
    internal static class GuiPeerBumpMapsFixture
    {
        private const int HoldSeconds = 300;
        private const int FirstCode = 1;
        private const int LastCode = 17;
        private static readonly Guid WhiteTexture = new("5748decc-f629-461c-9a36-a35a221fe21f");

        public static async Task RunAsync(SecondLifeClient peer, CancellationToken token)
        {
            var location = peer.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var created = new List<Guid>();
            try
            {
                for (var code = FirstCode; code <= LastCode; code++)
                {
                    // Two rows of 1 m cubes, 1.5 m apart, in front of (+X) the peer.
                    var index = code - FirstCode;
                    var column = index % 9;
                    var row = index / 9;
                    var position = location.Position + new Vector3(3f + (row * 1.5f), -6f + (column * 1.5f), 0f);
                    var cube = await peer.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
                    {
                        Scale = Vector3.One,
                        Placement = ObjectPlacement.Raycast,
                        RayStart = position + new Vector3(0, 0, 3),
                    }, token);
                    created.Add(cube.Id);
                    await peer.Objects.SetNameAsync(cube.Id, "LibFopSLop bump " + code, token);
                    for (var face = 0; face < 6; face++)
                    {
                        await peer.Objects.SetSurfaceFaceAsync(
                            cube.Id,
                            face,
                            new ObjectSurfaceFace(WhiteTexture, 255, 255, 255, 255, 1f, 1f, 0, 0, 0, (byte)code, 0, 0, Guid.Empty),
                            token);
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-peer-bump-maps",
                    code = "Ready",
                    objects = created,
                    holdSeconds = HoldSeconds,
                }));
                await Task.Delay(TimeSpan.FromSeconds(HoldSeconds), token);
            }
            finally
            {
                if (created.Count > 0)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    await peer.Objects.DeRezAsync(created, ObjectDeRezDestination.Trash, cancellationToken: cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-bump-maps", code = "Deleted", count = created.Count }));
                }
            }
        }
    }
}
