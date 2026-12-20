using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Unsaved editor text kept on disk while it is being edited, so a crash, a lost connection or closing the viewer
    /// does not lose work: the next time the item opens, the editor offers it back. One file per item (and object, for
    /// a script inside an object) under the account folder; removed once the text is saved or deliberately thrown away.
    /// Beyond upstream (the official editor keeps nothing between sessions).
    /// </summary>
    public sealed class ScriptDraftStore
    {
        private readonly string _directory;

        public ScriptDraftStore(string directory)
        {
            _directory = directory;
        }

        public static ScriptDraftStore ForAccount(string accountName) =>
            new(Path.Combine(ViewerPaths.AccountDirectory(accountName), "script-drafts"));

        private string PathFor(Guid itemId, Guid objectId) =>
            Path.Combine(_directory, objectId == Guid.Empty ? $"{itemId:N}.txt" : $"{objectId:N}-{itemId:N}.txt");

        /// <summary>The kept text and when it was written, or null.</summary>
        public (string Text, DateTime SavedUtc)? Read(Guid itemId, Guid objectId)
        {
            var path = PathFor(itemId, objectId);
            try
            {
                return File.Exists(path) ? (File.ReadAllText(path, Encoding.UTF8), File.GetLastWriteTimeUtc(path)) : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Writes the text (through a temporary file, so a crash mid-write keeps the previous draft).</summary>
        public bool Write(Guid itemId, Guid objectId, string text)
        {
            var path = PathFor(itemId, objectId);
            try
            {
                Directory.CreateDirectory(_directory);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public void Delete(Guid itemId, Guid objectId)
        {
            try
            {
                File.Delete(PathFor(itemId, objectId));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
