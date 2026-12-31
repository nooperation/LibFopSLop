using System.Buffers;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Packed vertices on their way to the graphics driver. They need megabytes for a moment, so the buffers are used again;
    /// but <see cref="ArrayPool{T}.Shared"/> kept two of 16 MB on a phone long after the last build, as it lets go only in a
    /// full collection. This pool is dropped when nothing was taken from it for a while.
    /// </summary>
    internal sealed class MeshUploadBuffers : ITrimmableCache
    {
        internal const int MaximumPooledBytes = 64 * 1024 * 1024;

        /// <summary>Longer than the pause between two builds of an avatar that keeps moving.</summary>
        internal const long IdleMilliseconds = 30_000;

        private readonly TimeProvider _time;
        private ArrayPool<byte> _pool = NewPool();
        private long _lastRent;
        private int _used;

        public MeshUploadBuffers(TimeProvider? time = null)
        {
            _time = time ?? TimeProvider.System;
        }

        public static MeshUploadBuffers Instance { get; } = new();

        public string Name => "meshUploadBuffers";

        public int TrimPriority => 5;

        // ArrayPool does not report what it holds
        public long EstimatedBytes => 0;

        /// <summary>At least <paramref name="length"/> bytes, with whatever was in them.</summary>
        public byte[] Rent(int length)
        {
            Interlocked.Exchange(ref _lastRent, _time.GetTimestamp());
            Volatile.Write(ref _used, 1);
            return Volatile.Read(ref _pool).Rent(length);
        }

        /// <summary>Also takes buffers rented before the pool was dropped.</summary>
        public void Return(byte[] buffer)
        {
            Volatile.Write(ref _used, 1);
            Volatile.Read(ref _pool).Return(buffer);
        }

        public long Trim(MemoryPressure level)
        {
            if (level >= MemoryPressure.Elevated)
            {
                Drop();
            }

            return 0;
        }

        public void TidyIdle()
        {
            if (_time.GetElapsedTime(Interlocked.Read(ref _lastRent)).TotalMilliseconds >= IdleMilliseconds)
            {
                Drop();
            }
        }

        private void Drop()
        {
            if (Interlocked.Exchange(ref _used, 0) != 0)
            {
                Volatile.Write(ref _pool, NewPool());
            }
        }

        private static ArrayPool<byte> NewPool() => ArrayPool<byte>.Create(MaximumPooledBytes, maxArraysPerBucket: 4);
    }
}
