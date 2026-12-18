namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Tests that set or depend on the process-wide <c>WorldTextureCompressionSupport</c> flags (BC availability
/// decides upload-only strips, slim cache entries and pixel release) run one class at a time.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TextureCompressionSupportCollection
{
    public const string Name = "Texture compression support";
}
