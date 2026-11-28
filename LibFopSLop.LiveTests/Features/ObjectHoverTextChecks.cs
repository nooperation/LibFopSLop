using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectHoverTextChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var rezPosition = location.Position + new Vector3(2, 0, 0);
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var created = await owner.Objects.CreateAsync(new ObjectCreation(rezPosition - new Vector3(0, 0, 10))
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = rezPosition + new Vector3(0, 0, 2),
            }, token);
            try
            {
                var script = await ObjectScriptChecks.RunAsync(owner, created.Id, token);
                using var changes = observer.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                var source = $$"""
                    default
                    {
                        state_entry()
                        {
                            llSetText("LibFopSLop {{nonce}}", <1.0, 0.5, 0.0>, 1.0);
                        }
                    }
                    """;
                await owner.Objects.UploadScriptAsync(created.Id, script.Details.Item.Id, source, running: true, token);

                // The simulator pushes an ObjectUpdate with the new Text field when llSetText runs.
                ObjectChangedEvent? hover = null;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                try
                {
                    while (await reader.MoveNextAsync().AsTask().WaitAsync(deadline.Token))
                    {
                        if (reader.Current.Object.Id == created.Id && reader.Current.Object.Text?.Contains(nonce, StringComparison.Ordinal) == true)
                        {
                            hover = reader.Current;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }

                if (hover is null)
                {
                    throw new LiveCheckException("HoverTextUpdateNotObserved");
                }

                if (hover.Object.TextColor is not { Length: 4 } color || color[0] != 255 || color[1] != 128)
                {
                    throw new LiveCheckException("HoverTextColourMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-hover-text",
                    code = "HoverTextAndColourObserved",
                    objectId = created.Id,
                    text = hover.Object.Text,
                    textColor = color,
                }));
            }
            finally
            {
                await owner.Objects.DeleteAsync(created.Id, token);
            }
        }
    }
}