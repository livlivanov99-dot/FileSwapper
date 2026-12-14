using System.Security.Cryptography;

namespace FileSwapper.Core;

public sealed record SendBatch(TransferManifest Manifest, IReadOnlyDictionary<string, string> Sources)
{
    internal Dictionary<string, byte[]> Digests { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool DeliveryConfirmed { get; set; }
    public IReadOnlyList<string> Directories { get; init; } = Array.Empty<string>();
    public static SendBatch Create(IEnumerable<string> paths,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var entries = new List<Entry>(); var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var directories = new List<string>();
        void Add(string source, string relative)
        {
            token.ThrowIfCancellationRequested();
            if (entries.Count >= 20000) throw new IOException("В одной передаче допускается до 20 000 файлов и папок.");
            var info = new FileInfo(source);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Символические ссылки и точки подключения не передаются: " + source);
            bool directory = (info.Attributes & FileAttributes.Directory) != 0;
            entries.Add(new(relative, directory ? 0 : info.Length, directory));
            if (directory) { directories.Add(source); foreach (var child in System.IO.Directory.EnumerateFileSystemEntries(source).Order(StringComparer.OrdinalIgnoreCase)) Add(child, relative + "/" + System.IO.Path.GetFileName(child)); }
            else sources.Add(relative, source);
        }
        foreach (string source in paths.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(source));
            if (string.IsNullOrWhiteSpace(name) || !roots.Add(name)) throw new IOException("Выберите файлы с различными именами верхнего уровня.");
            Add(source, name);
        }
        var manifest = new TransferManifest(entries); FileSafety.Validate(manifest); return new(manifest, sources) { Directories = directories };
    }
}

public static class FileSafety
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$" };
    public static long Validate(TransferManifest manifest)
    {
        if (manifest.Entries is not { Count: > 0 and <= 20000 }) throw new IOException("Некорректное количество файлов.");
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase); long total = 0;
        foreach (var entry in manifest.Entries)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Path) || entry.Path.Length > 240 || entry.Length < 0 || entry.Directory && entry.Length != 0) throw new IOException("Некорректный файл.");
            foreach (var part in entry.Path.Split('/'))
                if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') || part.Any(c => c < 32 || "<>:\"\\|?*".Contains(c)) || Reserved.Contains(part.Split('.')[0])) throw new IOException("Недопустимый путь: " + entry.Path);
            if (!entries.TryAdd(entry.Path, entry)) throw new IOException("Повторяющийся путь.");
            total = checked(total + entry.Length);
        }
        foreach (var entry in manifest.Entries)
        {
            int i = entry.Path.LastIndexOf('/');
            if (i >= 0 && (!entries.TryGetValue(entry.Path[..i], out var parent) || !parent.Directory)) throw new IOException("Не найдена родительская папка.");
        }
        return total;
    }
    public static void EnsureNoLinks(string path)
    {
        for (DirectoryInfo? dir = new(System.IO.Path.GetFullPath(path)); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Папка приёма содержит точку подключения. Выберите обычную папку.");
    }
    public static string PathInside(string root, string relative)
    {
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!full.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Путь за пределами папки.");
        return full;
    }
    public static string CommitRoot(string staged, string destination)
    {
        string name = System.IO.Path.GetFileName(staged); bool directory = System.IO.Directory.Exists(staged);
        string stem = directory ? name : System.IO.Path.GetFileNameWithoutExtension(name); string ext = directory ? "" : System.IO.Path.GetExtension(name);
        for (int n = 0; n < 10000; n++)
        {
            string target = System.IO.Path.Combine(destination, n == 0 ? name : $"{stem} ({n}){ext}");
            if (File.Exists(target) || System.IO.Directory.Exists(target)) continue;
            try { if (directory) System.IO.Directory.Move(staged, target); else File.Move(staged, target, false); return target; }
            catch (IOException) when (File.Exists(target) || System.IO.Directory.Exists(target)) { }
        }
        throw new IOException("Не удалось подобрать свободное имя.");
    }
}
