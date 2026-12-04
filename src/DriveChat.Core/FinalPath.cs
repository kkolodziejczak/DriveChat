using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DriveChat.Core;

/// <summary>The one path Windows itself uses for a folder, whatever links, short names or spellings led there.</summary>
internal static class FinalPath
{
    /// <summary>Null when the folder cannot be opened, for example because it is not there.</summary>
    public static string? Of(string folder)
    {
        using var handle = CreateFileW(folder, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, BackupSemantics, 0);
        if (handle.IsInvalid) return null;
        var path = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, path, path.Capacity, 0);
        return length is > 0 and < 1024 ? path.ToString() : null;
    }

    public static bool IsWithin(string folder, string outer) =>
        (folder.TrimEnd('\\') + '\\').StartsWith(outer.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    private const int BackupSemantics = 0x02000000; // lets CreateFile open a folder

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, int access, FileShare share, nint security, FileMode mode, int flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int length, int flags);
}
