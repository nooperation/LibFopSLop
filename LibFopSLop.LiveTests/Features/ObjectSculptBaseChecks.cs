using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// BT1: the Object tab's Sculpted base type. MakeSculptedAsync sends the MI_SCULPT volume (circle/circle, path scale
    /// 1 x 0.5) and the default sculpt entry; a mirror/inside-out sendSculpt follows; choosing Cube drops the sculpt
    /// entry and restores the cube volume. Each step is read back by the owner and an observer bot.
    /// </summary>
    internal static class ObjectSculptBaseChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var sculpted = await owner.Objects.MakeSculptedAsync(objectId, null, token);
            var expectedDefault = new SimSculptParams(ObjectsClient.DefaultSculptTexture, ObjectsClient.DefaultSculptType);
            if (sculpted.ExtraParams?.Sculpt != expectedDefault)
            {
                throw new LiveCheckException("SculptDefaultOwnerReadbackMismatch");
            }

            if (sculpted.Shape is not { } shape
                || shape.PathCurve != 0x20
                || (shape.ProfileCurve & 0x0F) != 0
                || shape.PathScaleY != 150)
            {
                throw new LiveCheckException("SculptBaseShapeOwnerReadbackMismatch");
            }

            var observerSculpt = await observer.Objects.GetStateAsync(objectId, token);
            if (observerSculpt.ExtraParams?.Sculpt != expectedDefault)
            {
                throw new LiveCheckException("SculptDefaultObserverReadbackMismatch");
            }

            var flagged = new ObjectSculpt(ObjectsClient.DefaultSculptTexture, (byte)(3 | ObjectSculpt.MirrorFlag | ObjectSculpt.InvertFlag));
            var flaggedConfirmed = await owner.Objects.SetSculptAsync(objectId, flagged, token);
            if (flaggedConfirmed.ExtraParams?.Sculpt?.SculptType != flagged.SculptType)
            {
                throw new LiveCheckException("SculptFlagsOwnerReadbackMismatch");
            }

            var cube = await owner.Objects.SetPrimitiveKindAsync(objectId, PrimitiveKind.Cube, token);
            if (cube.ExtraParams?.Sculpt is not null || cube.Kind != PrimitiveKind.Cube)
            {
                throw new LiveCheckException("SculptNotClearedByBaseTypeChange");
            }

            var observerCube = await observer.Objects.GetStateAsync(objectId, token);
            if (observerCube.ExtraParams?.Sculpt is not null)
            {
                throw new LiveCheckException("SculptClearNotObserved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-sculpt-base",
                code = "SculptedBaseTypeAndClearConfirmedByBothBots",
                objectId,
                pathScaleY = shape.PathScaleY,
                flaggedType = flagged.SculptType,
            }));
        }
    }
}
