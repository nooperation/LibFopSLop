using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Lets the memory budget release the JPEG2000 decoder's pooled sample buffers. A London City heap walk found
    /// the pool holding 124 MB of component arrays between decodes; losing them only costs fresh allocations on
    /// the next decodes, so they go before any cache whose loss is visible.
    /// </summary>
    internal sealed class DecoderBufferTrim : ITrimmableCache
    {
        public static DecoderBufferTrim Instance { get; } = new();

        public string Name => "jpeg2000SamplePool";

        public int TrimPriority => 5;

        // ArrayPool does not report what it holds.
        public long EstimatedBytes => 0;

        public long Trim(MemoryPressure level)
        {
            if (level >= MemoryPressure.Elevated)
            {
                Jpeg2000Decoder.TrimPooledBuffers();
                Interlocked.Increment(ref _trims);
            }

            return 0;
        }

        /// <summary>
        /// Periodic: drops the pool after <paramref name="idleMilliseconds"/> without a decode. Memory pressure stays
        /// Normal in a settled region, so without this the pool kept its peak (~120 MB) for the whole session.
        /// </summary>
        public void TrimIfIdle(long idleMilliseconds)
        {
            if (Jpeg2000Decoder.TrimPooledBuffersIfIdle(idleMilliseconds) == true)
            {
                Interlocked.Increment(ref _idleTrims);
            }
        }

        // Not with the 3D view's upkeep: without a view, pictures of profiles and the own outfit still fill the pool
        public void TidyIdle()
        {
            TrimIfIdle(15_000);
            // The buffers the decoded pictures are written to: the same story one step later
            TextureImageService.TrimDecodeBuffersIfIdle(15_000);
        }

        private long _idleTrims;

        /// <summary>Times the pool was dropped because decoding went idle.</summary>
        public long IdleTrims => Interlocked.Read(ref _idleTrims);

        private long _trims;

        /// <summary>Times the pool was dropped.</summary>
        public long Trims => Interlocked.Read(ref _trims);
    }
}
