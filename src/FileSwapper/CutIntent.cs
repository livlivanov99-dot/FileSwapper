using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace FileSwapper;
public sealed record CutIntent(uint Sequence)
{
    public static CutIntent? Capture(string[] paths)
    {
        try
        {
            uint sequence = GetClipboardSequenceNumber(); var data = Clipboard.GetDataObject();
            return data != null && Matches(data, paths) && sequence == GetClipboardSequenceNumber() ? new(sequence) : null;
        }
        catch (Exception ex) when (ex is ExternalException or IOException or ArgumentException) { return null; }
    }
    public static bool Matches(IDataObject data, string[] paths)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] clipboardPaths) return false;
        byte[]? effect = data.GetData("Preferred DropEffect") switch { MemoryStream stream => stream.ToArray(), byte[] bytes => bytes, _ => null };
        if (effect is not { Length: >= 4 } || BitConverter.ToUInt32(effect, 0) != 2) return false;
        return paths.Select(Path.GetFullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).SequenceEqual(clipboardPaths.Select(Path.GetFullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
    }
    public void ClearIfUnchanged() { try { if (Sequence == GetClipboardSequenceNumber()) Clipboard.Clear(); } catch (ExternalException) { } }
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
}
