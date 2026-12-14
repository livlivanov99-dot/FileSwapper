using System.Runtime.InteropServices;

namespace FileSwapper.Core;

public static class DestinationStorage
{
    // Query the destination directory itself: DriveInfo rejects UNC roots and
    // extended paths (\\?\C:\...), although FileStream can write to them.
    // Available-to-caller also respects quotas on network shares.
    public static long? TryGetAvailableBytes(string directory)
    {
        string full = Path.GetFullPath(directory);
        if (OperatingSystem.IsWindows())
        {
            string query = Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar;
            return GetDiskFreeSpaceEx(query, out ulong available, out _, out _)
                ? (long)Math.Min(available, (ulong)long.MaxValue) : null;
        }
        try { var drive = new DriveInfo(Path.GetPathRoot(full)!); return drive.IsReady ? drive.AvailableFreeSpace : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static void EnsureCapacity(string directory, long bytes)
    {
        long? available = TryGetAvailableBytes(directory);
        // Some writable providers cannot report capacity. In that case let the
        // actual writes decide, retaining originals and cleaning staging on error.
        if (available is long free && (bytes > free || free - bytes < 1024 * 1024))
            throw new IOException("На принимающем компьютере недостаточно места.");
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetDiskFreeSpaceEx(string directory, out ulong availableToCaller, out ulong total, out ulong free);
}
