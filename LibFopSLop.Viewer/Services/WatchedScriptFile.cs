using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The file a script is edited in elsewhere (LLLiveLSLFile, llpreviewscript.cpp:182-215). It is looked at rather than
    /// watched, because many editors save by putting a new file in place of the old one. The file goes away with the editor.
    /// </summary>
    public sealed class WatchedScriptFile(string path) : IDisposable
    {
        private const long MostBytes = 1024 * 1024;

        private string _known = string.Empty;
        private (DateTime Written, long Length) _stamp;
        private bool _logged;

        public string Path { get; } = path;

        private string LogPath => Path + ".log";

        /// <summary>Puts <paramref name="text"/> in the file, unless it is there already.</summary>
        public void Write(string text)
        {
            if (File.Exists(Path) && string.Equals(_known, text, StringComparison.Ordinal))
            {
                return;
            }

            File.WriteAllText(Path, text, new UTF8Encoding(false));
            _known = text;
            _stamp = Stamp();
        }

        /// <summary>The new text when someone else has written to the file since the last look; otherwise null.</summary>
        public string? ReadChange()
        {
            try
            {
                var stamp = Stamp();
                // An editor that is still writing can leave the file empty for a moment
                if (stamp == _stamp || stamp.Length is 0 or > MostBytes)
                {
                    return null;
                }

                using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = reader.ReadToEnd();
                _stamp = stamp;
                if (string.Equals(text, _known, StringComparison.Ordinal))
                {
                    return null;
                }

                _known = text;
                return text;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Still held by the other program: the next look finds it
                return null;
            }
        }

        /// <summary>The compiler's messages, in a file beside the script (logErrorsToFile, llpreviewscript.cpp:1669).</summary>
        public void WriteErrors(IReadOnlyList<string> errors, DateTimeOffset now)
        {
            var text = new StringBuilder().Append("// ").AppendLine(now.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).AppendLine();
            foreach (var error in errors)
            {
                text.AppendLine(new string(error.Where(static letter => char.IsControl(letter) == false).ToArray()));
            }

            File.WriteAllText(LogPath, text.ToString(), new UTF8Encoding(false));
            _logged = true;
        }

        public void Dispose()
        {
            TryDelete(Path);
            if (_logged)
            {
                TryDelete(LogPath);
            }
        }

        private (DateTime Written, long Length) Stamp()
        {
            var info = new FileInfo(Path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : _stamp;
        }

        private static void TryDelete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Left in the temporary folder when the other program holds it
            }
        }
    }
}
