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
                            llSetTimerEvent(2.0);
                        }
                        timer()
                        {
                            llSetText("", <0.0, 0.0, 0.0>, 0.0);
                            llSetTimerEvent(0.0);
                        }
                    }
                    """;
                await owner.Objects.UploadScriptAsync(created.Id, script.Details.Item.Id, source, running: true, token);

                // The simulator pushes an ObjectUpdate with the new Text field when llSetText runs, and a later
                // update without the text (the compressed FLAGS_TEXT clear) after llSetText("").
                ObjectChangedEvent? hover = null;
                ObjectChangedEvent? cleared = null;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                try
                {
                    while (await reader.MoveNextAsync().AsTask().WaitAsync(deadline.Token))
                    {
                        if (reader.Current.Object.Id != created.Id)
                        {
                            continue;
                        }

                        if (hover is null && reader.Current.Object.Text?.Contains(nonce, StringComparison.Ordinal) == true)
                        {
                            hover = reader.Current;
                        }
                        else if (hover is not null && string.IsNullOrEmpty(reader.Current.Object.Text) == true)
                        {
                            cleared = reader.Current;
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

                if (cleared is null)
                {
                    throw new LiveCheckException("HoverTextClearNotObserved");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-hover-text",
                    code = "HoverTextColourAndClearObserved",
                    objectId = created.Id,
                    text = hover.Object.Text,
                    textColor = color,
                    clearedText = cleared.Object.Text,
                }));
            }
            finally
            {
                await owner.Objects.DeleteAsync(created.Id, token);
            }
        }
    }
}
