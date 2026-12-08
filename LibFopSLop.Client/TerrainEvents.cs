namespace LibFopSLop.Client
{
    public sealed record TerrainPatchReceivedEvent(
        ulong RegionHandle,
        byte LayerType,
        int PatchX,
        int PatchY,
        int Size,
        float[] Heights) : ClientEvent;

    /// <summary>
    /// The region wind lattice from a LayerData wind layer: 16x16 X and Y velocity samples in m/s, row-major from the
    /// region's south-west corner, before the viewer's WIND_SCALE_HACK factor of two.
    /// </summary>
    public sealed record RegionWindReceivedEvent(ulong RegionHandle, float[] VelocityX, float[] VelocityY) : ClientEvent;
}
