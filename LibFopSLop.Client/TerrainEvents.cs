namespace LibFopSLop.Client
{
    public sealed record TerrainPatchReceivedEvent(
        ulong RegionHandle,
        byte LayerType,
        int PatchX,
        int PatchY,
        int Size,
        float[] Heights) : ClientEvent;
}
