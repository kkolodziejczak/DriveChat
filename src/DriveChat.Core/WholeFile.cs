using System.Text;

namespace DriveChat.Core;

/// <summary>Writes a file that others, such as a sync app, only ever see complete. Several programs may write at once.</summary>
internal static class WholeFile
{
    /// <summary>Keeps the file when it is already there.</summary>
    public static void Create(string path, string text) => Write(path, text, () => File.Exists(path), overwrite: false);

    public static void Replace(string path, string text) => Write(path, text, () => false, overwrite: true);

    private static void Write(string path, string text, Func<bool> isDone, bool overwrite)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
        {
            file.Write(Encoding.UTF8.GetBytes(text));
            file.Flush(flushToDisk: true); // else a power cut can keep the move but not the text
        }
        try
        {
            // Another program has the file open for a moment. Each writer waits for the disk, so on a slow one the wait is long.
            var giveUpAt = Environment.TickCount64 + 2000;
            while (true)
            {
                try
                {
                    File.Move(temporary, path, overwrite);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (isDone()) return;
                    if (Environment.TickCount64 > giveUpAt) throw;
                    Thread.Sleep(Random.Shared.Next(5, 30)); // not in step with the other writers
                }
            }
        }
        finally { File.Delete(temporary); } // nothing is left of it after a move
    }
}
