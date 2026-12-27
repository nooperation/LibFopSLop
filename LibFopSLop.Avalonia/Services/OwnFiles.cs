using System.Diagnostics;
using System.Text;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services;

/// <summary>A file that could not be written, why, and since when (<see cref="Stopwatch"/> time).</summary>
internal sealed record UnsavedFile(string Path, Exception Reason, long Since);

/// <summary>
/// Writes the files with what belongs to the user. Each is written beside the old one and put in its place when it is whole and on
/// the disk, so neither a full disk nor a power cut leaves half a file. What cannot be written is kept and written later.
/// </summary>
internal static class OwnFiles
{
    private static readonly UTF8Encoding s_encoding = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Lock s_gate = new();
    private static readonly Dictionary<string, Entry> s_unsaved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A file could not be written, or could be again. Raised on any thread.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<UnsavedFile> Unsaved
    {
        get
        {
            lock (s_gate)
            {
                return [.. s_unsaved.Values.Select(static entry => entry.File)];
            }
        }
    }

    public static bool IsDiskFull(Exception exception) => exception is IOException && (exception.HResult & 0xFFFF) is 0x70 or 0x27 or 28;

    /// <summary>Replaces the file. When that fails the text is kept for <see cref="Retry"/>, and the caller gets the exception.</summary>
    public static void Write(string path, string text) => Save(path, s_encoding.GetBytes(text), isWhole: true);

    /// <summary>Adds to the end of the file, all of it or nothing; kept like in <see cref="Write"/> when that fails.</summary>
    public static void Append(string path, string text) => Save(path, s_encoding.GetBytes(text), isWhole: false);

    /// <summary>Replaces the file; nothing is kept when that fails.</summary>
    public static void Replace(string path, string text, Encoding? encoding = null)
    {
        encoding ??= s_encoding;
        Replace(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
    }

    public static void Replace(string path, byte[] bytes)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0))
            {
                DiskRoom.ThrowIfPretendedFull();
                stream.Write(bytes);
                // Otherwise the new name can reach the disk before the text does, and a power cut leaves a file of zeros
                stream.Flush(flushToDisk: true);
            }

            MoveInPlace(temporary, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Tries the kept texts again. Those of files that somebody else writes (<see cref="NoteUnsaved"/>) are not here.</summary>
    public static void Retry()
    {
        Entry[] entries;
        lock (s_gate)
        {
            entries = [.. s_unsaved.Values.Where(static entry => entry.Bytes is not null)];
        }

        foreach (var entry in entries)
        {
            try
            {
                Save(entry.File.Path, [], isWhole: null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Still kept
            }
        }
    }

    /// <summary>Tells that a file could not be written whose text the caller keeps and writes again itself.</summary>
    public static void NoteUnsaved(string path, Exception reason)
    {
        lock (s_gate)
        {
            Keep(path, null, isWhole: false, reason);
        }

        Changed?.Invoke();
    }

    public static void NoteSaved(string path)
    {
        lock (s_gate)
        {
            if (s_unsaved.Remove(path) == false)
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Writes to the end of the open file. A part that was written before the disk was full is taken away again.</summary>
    internal static void AppendWhole(FileStream stream, byte[] bytes)
    {
        var start = stream.Length;
        try
        {
            DiskRoom.ThrowIfPretendedFull();
            stream.Write(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try
            {
                stream.SetLength(start);
            }
            catch (Exception second) when (second is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Half a line stays in {stream.Name}: {second}");
            }

            throw;
        }
    }

    /// <summary>All under one lock, so that a later text never loses against an earlier one that is tried again.</summary>
    private static void Save(string path, byte[] bytes, bool? isWhole)
    {
        var wasUnsaved = false;
        try
        {
            lock (s_gate)
            {
                if (s_unsaved.TryGetValue(path, out var kept) && kept.Bytes is not null)
                {
                    wasUnsaved = true;
                    if (isWhole != true)
                    {
                        bytes = [.. kept.Bytes, .. bytes];
                        isWhole = kept.IsWhole;
                    }
                }

                if (isWhole is not { } whole)
                {
                    // Written meanwhile
                    return;
                }

                try
                {
                    if (whole)
                    {
                        Replace(path, bytes);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
                        AppendWhole(stream, bytes);
                    }

                    s_unsaved.Remove(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Keep(path, bytes, whole, exception);
                    wasUnsaved = true;
                    throw;
                }
            }
        }
        finally
        {
            if (wasUnsaved)
            {
                Changed?.Invoke();
            }
        }
    }

    private static void Keep(string path, byte[]? bytes, bool isWhole, Exception reason)
    {
        var since = s_unsaved.TryGetValue(path, out var earlier) ? earlier.File.Since : Stopwatch.GetTimestamp();
        s_unsaved[path] = new Entry(new UnsavedFile(path, reason, since), bytes, isWhole);
    }

    /// <summary>Virus scanners and search indexes open a new file for a moment, and it cannot be replaced meanwhile.</summary>
    private static void MoveInPlace(string temporary, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (attempt < 4 && exception is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(10 * attempt);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not delete {path}: {exception}");
        }
    }

    private sealed record Entry(UnsavedFile File, byte[]? Bytes, bool IsWhole);
}
