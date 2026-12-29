namespace LibFopSLop.Avalonia.Services
{
    public enum DroppedFileUse
    {
        None,
        Upload,
        Animation,
        Model,

        /// <summary>glTF: a model, or only its materials.</summary>
        ModelOrMaterials,
        Objects,
    }

    /// <summary>What files dropped on the main window are for: the window that opens is the one of the File menu.</summary>
    public static class DroppedFiles
    {
        public static DroppedFileUse UseOf(string path)
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".bvh" or ".anim" => DroppedFileUse.Animation,
                ".dae" or ".obj" => DroppedFileUse.Model,
                ".gltf" or ".glb" => DroppedFileUse.ModelOrMaterials,
                ".json" => DroppedFileUse.Objects,
                _ => BulkUploadPlanner.Classify(path) is null ? DroppedFileUse.None : DroppedFileUse.Upload,
            };
        }

        /// <summary>The use of all of them together; several files at once can only be uploaded as they are.</summary>
        public static DroppedFileUse UseOf(IReadOnlyList<string> paths)
        {
            return paths switch
            {
                [] => DroppedFileUse.None,
                [var single] => UseOf(single),
                _ => paths.Any(path => BulkUploadPlanner.Classify(path) is not null) ? DroppedFileUse.Upload : DroppedFileUse.None,
            };
        }
    }
}
