namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>File > Upload > Multiple files… / Folder… (File.UploadBulk, File.UploadBulkFolder).</summary>
    public partial class MainViewModel
    {
        /// <summary>A bulk upload request: picked files, or every file below a picked folder.</summary>
        public sealed record BulkUploadRequest(bool Folder);

        public event EventHandler<BulkUploadRequest>? BulkUploadRequested;

        /// <summary>BulkUpload2KTextures (persisted, default on).</summary>
        public bool BulkUpload2KTextures
        {
            get => _settings.BulkUpload2KTextures;
            set
            {
                if (_settings.BulkUpload2KTextures == value)
                {
                    return;
                }

                _settings.BulkUpload2KTextures = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        internal void RequestBulkUpload(bool folder)
        {
            if (State == SessionState.Connected)
            {
                BulkUploadRequested?.Invoke(this, new BulkUploadRequest(folder));
            }
        }
    }
}
