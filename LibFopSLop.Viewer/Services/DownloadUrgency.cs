namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How near the camera the nearest thing is that waits for a download.</summary>
    public sealed class DownloadUrgency(float distance)
    {
        private float _distance = Sane(distance);

        public float Distance => Volatile.Read(ref _distance);

        /// <summary>Something else wants the same download; a nearer one brings it forward.</summary>
        public void Raise(float distance)
        {
            distance = Sane(distance);
            if (distance < Distance)
            {
                Volatile.Write(ref _distance, distance);
            }
        }

        private static float Sane(float distance) => float.IsNaN(distance) ? float.MaxValue : Math.Clamp(distance, 0f, float.MaxValue);
    }
}
