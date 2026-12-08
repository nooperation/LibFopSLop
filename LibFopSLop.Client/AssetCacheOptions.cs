namespace LibFopSLop.Client
{
    /// <summary>Persistent storage for immutable, UUID-addressed asset bytes, shared across client restarts.</summary>
    public sealed record AssetCacheOptions
    {
        public bool Enabled { get; init; } = true;

        /// <summary>A dedicated versioned subdirectory is created here. No credentials or capability URLs are stored.</summary>
        public string DirectoryPath { get; init; } = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "LibFopSLop", "assets");

        public long MaximumBytes { get; init; } = 2L * 1024 * 1024 * 1024;

        /// <summary>Larger downloads are returned normally but are not stored on disk.</summary>
        public int MaximumAssetBytes { get; init; } = 64 * 1024 * 1024;

        internal AssetCacheOptions Normalize()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(DirectoryPath);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaximumBytes);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaximumAssetBytes);
            return this with { DirectoryPath = Path.GetFullPath(DirectoryPath) };
        }
    }

    /// <summary>A disk-cache failure; the asset request still falls back to the network when possible.</summary>
    public sealed record AssetCacheDiagnosticEvent(string Operation, string Message) : ClientEvent;
}
