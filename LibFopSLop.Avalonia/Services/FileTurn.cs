using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.Services;

/// <summary>One viewer at a time reads a file and writes it back. Held for the few milliseconds that takes, on one thread.</summary>
internal sealed class FileTurn : IDisposable
{
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(2);
    private readonly Mutex? _mutex;
    private readonly bool _isHeld;

    private FileTurn(string path)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        try
        {
            _mutex = new Mutex(initiallyOwned: false, $"FopSLopViewer-{name}");
            _isHeld = _mutex.WaitOne(s_patience);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            // A viewer started with other rights holds the name
        }
        catch (AbandonedMutexException)
        {
            // The other viewer ended in the middle; files are replaced whole, so the file is good
            _isHeld = true;
        }
    }

    /// <summary>Goes on without the turn after two seconds: a viewer that hangs must not keep the others from saving.</summary>
    public static FileTurn Wait(string path) => new(path);

    public void Dispose()
    {
        if (_isHeld)
        {
            _mutex?.ReleaseMutex();
        }

        _mutex?.Dispose();
    }
}
