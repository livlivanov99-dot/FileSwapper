using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FileSwapper.Core;
public record MoveCleanupResult(int RemovedFiles, IReadOnlyList<string> RetainedPaths);
public static class MoveCleanup
{
    // Ordinary transfers always copy. DELETE access and a handle that forbids
    // writers/replacements protect the hash check and deletion as one operation.
    public static async Task<MoveCleanupResult> RemoveConfirmedSourcesAsync(SendBatch batch, CancellationToken token)
    {
        if (!batch.DeliveryConfirmed) throw new InvalidOperationException("Нет подтверждения доставки: оригиналы сохранены.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Безопасное удаление оригиналов поддерживается в Windows.");
        var retained = new List<string>(); int removed = 0;
        foreach (var entry in batch.Manifest.Entries.Where(e => !e.Directory))
        {
            token.ThrowIfCancellationRequested(); string path = batch.Sources[entry.Path];
            try
            {
                FileSafety.EnsureNoLinks(Path.GetDirectoryName(path)!);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Ссылка вместо исходного файла.");
                using var handle = CreateFile(path, 0x80010000, 1, IntPtr.Zero, 3, 0x08000000 | 0x00200000, IntPtr.Zero);
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                using var stream = new FileStream(handle, FileAccess.Read, 128 * 1024, false);
                if (stream.Length != entry.Length || !batch.Digests.TryGetValue(entry.Path, out var sent) || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(stream, token), sent)) throw new IOException("Исходный файл изменился.");
                var disposition = new Disposition { DeleteFile = true };
                if (!SetFileInformationByHandle(handle, 4, ref disposition, (uint)Marshal.SizeOf<Disposition>())) throw new Win32Exception(Marshal.GetLastWin32Error());
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { retained.Add(path); }
        }
        foreach (var directory in batch.Directories.OrderByDescending(p => p.Length))
        {
            token.ThrowIfCancellationRequested();
            try { FileSafety.EnsureNoLinks(directory); Directory.Delete(directory, false); }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (!retained.Contains(directory, StringComparer.OrdinalIgnoreCase)) retained.Add(directory); }
        }
        return new(removed, retained);
    }
    [StructLayout(LayoutKind.Sequential)] struct Disposition { [MarshalAs(UnmanagedType.Bool)] public bool DeleteFile; }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref Disposition information, uint size);
}
