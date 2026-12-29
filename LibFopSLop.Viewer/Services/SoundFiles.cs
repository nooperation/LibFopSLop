using LibFopSLop.Client.Sounds;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Sound files of the resident for the upload: a <c>.wav</c> becomes Ogg Vorbis, an <c>.ogg</c> is sent as it is.</summary>
    public static class SoundFiles
    {
        /// <summary>The bytes to upload.</summary>
        /// <exception cref="SoundFileException">The grid would not take the sound.</exception>
        public static byte[] Prepare(byte[] file)
        {
            ArgumentNullException.ThrowIfNull(file);
            Check(file);
            return IsVorbis(file) ? file : VorbisEncoder.Encode(WaveSound.Read(file).Samples);
        }

        /// <summary>Whether a file can be used, from what its start says; quick enough for a folder of them.</summary>
        public static bool IsUsable(string path)
        {
            try
            {
                Check(File.ReadAllBytes(path));
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SoundFileException)
            {
                return false;
            }
        }

        private static bool IsVorbis(ReadOnlySpan<byte> file) => file.StartsWith("OggS"u8);

        private static void Check(ReadOnlySpan<byte> file)
        {
            if (IsVorbis(file) == false)
            {
                WaveSound.Check(file);
            }
        }
    }
}
