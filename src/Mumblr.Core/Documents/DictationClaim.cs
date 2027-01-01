using System.Security.Cryptography;
using System.Text;

namespace Mumblr.Core.Documents;

/// <summary>
/// Says to the other mumblr windows on this computer that a dictation is taken: by the window it belongs to, or by
/// one that is fetching its text. A named mutex nobody ever locks; it is there as long as somebody holds it, and
/// gone with the process, also with one that was killed. A file would stay.
/// </summary>
public sealed class DictationClaim : IDisposable
{
    private readonly Mutex? mutex;

    private DictationClaim(Mutex? mutex) => this.mutex = mutex;

    /// <summary>Null when somebody else has it.</summary>
    public static DictationClaim? TryTake(string markdownPath)
    {
        try
        {
            var mutex = new Mutex(false, NameOf(markdownPath), out var isNew);
            if (isNew)
                return new DictationClaim(mutex);

            mutex.Dispose();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // It is there and not for us: a mumblr that was started as administrator.
            return null;
        }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException)
        {
            // Nobody can be asked here, and that is no reason to refuse.
            return new DictationClaim(null);
        }
    }

    public static bool IsTaken(string markdownPath)
    {
        try
        {
            if (!Mutex.TryOpenExisting(NameOf(markdownPath), out var mutex))
                return false;

            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>A name must not have a backslash in it, and a path can be longer than one may be.</summary>
    private static string NameOf(string markdownPath)
    {
        var path = Path.GetFullPath(markdownPath);
        if (OperatingSystem.IsWindows())
            path = path.ToUpperInvariant();
        return $"mumblr-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))}";
    }

    public void Dispose() => mutex?.Dispose();
}
