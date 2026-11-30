using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectTouchChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient actor, Guid objectId, CancellationToken token)
        {
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var nonce = $"LibFopSLop touch {Guid.NewGuid():N}";
            var source = $$"""
                string report(string phase, key id)
                {
                    integer face = llDetectedTouchFace(0);
                    vector uv = llDetectedTouchUV(0);
                    vector st = llDetectedTouchST(0);
                    vector pos = llDetectedTouchPos(0);
                    vector normal = llDetectedTouchNormal(0);
                    vector binormal = llDetectedTouchBinormal(0);
                    string text = "{{nonce}} " + phase + " " + (string)id;
                    text = text + " face=" + (string)face;
                    text = text + " uv=" + (string)llRound(uv.x * 1000) + "," + (string)llRound(uv.y * 1000) + "," + (string)llRound(uv.z * 1000);
                    text = text + " st=" + (string)llRound(st.x * 1000) + "," + (string)llRound(st.y * 1000) + "," + (string)llRound(st.z * 1000);
                    text = text + " pos=" + (string)llRound(pos.x * 1000) + "," + (string)llRound(pos.y * 1000) + "," + (string)llRound(pos.z * 1000);
                    text = text + " normal=" + (string)llRound(normal.x * 1000) + "," + (string)llRound(normal.y * 1000) + "," + (string)llRound(normal.z * 1000);
                    text = text + " binormal=" + (string)llRound(binormal.x * 1000) + "," + (string)llRound(binormal.y * 1000) + "," + (string)llRound(binormal.z * 1000);
                    return text;
                }
                default
                {
                    touch_start(integer count)
                    {
                        llInstantMessage(llGetOwner(), report("start", llDetectedKey(0)));
                    }
                    touch_end(integer count)
                    {
                        llInstantMessage(llGetOwner(), report("end", llDetectedKey(0)));
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("TouchScriptCompilationUnconfirmed:" + string.Join(" | ", compilation.Errors));
            }

            // A headless client has no renderer pick, so the caller supplies the SurfaceInfo the viewer would compute.
            var surface = new TouchSurfaceInfo(
                new Vector3(0.25f, 0.75f, 0),
                new Vector3(0.125f, 0.25f, 0.375f),
                3,
                new Vector3(120.5f, 130.25f, 25.75f),
                new Vector3(0, 0, 1),
                new Vector3(1, 0, 0));
            await actor.Objects.RequestTouchAsync(objectId, surface, token);
            var suffix = " face=3 uv=250,750,0 st=125,250,375 pos=120500,130250,25750 normal=0,0,1000 binormal=1000,0,0";
            var expectedStart = $"{nonce} start {actor.Avatar.Id:D}{suffix}";
            var expectedEnd = $"{nonce} end {actor.Avatar.Id:D}{suffix}";
            var started = false;
            var ended = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId != objectId || message.OwnerId != owner.Avatar.Id)
                    {
                        continue;
                    }

                    started |= message.Text == expectedStart;
                    ended |= message.Text == expectedEnd;
                    if (started == true && ended == true)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-touch",
                            code = "ScriptConfirmedStartEndAndSuppliedSurfaceInfo",
                            objectId,
                        }));
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ObjectTouchResponseTimeout");
            }

            if (started == true || ended == true)
            {
                throw new LiveCheckException("ObjectTouchSurfaceMismatch");
            }

            throw new LiveCheckException("ObjectTouchObserverEnded");
        }
    }
}
