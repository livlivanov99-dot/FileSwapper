using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace FileSwapper.Core;

public record Peer(string Id, string Name, string Address, int Port, string Side = "Right", bool Enabled = true, bool Paused = false);
public record DiscoveredPeer(string Id, string Name, string Address, int Port, DateTime Seen, bool Paused = false);
public record Entry(string Path, long Length, bool Directory);
public record TransferManifest(List<Entry> Entries);
public record TransferProgress(string PeerId, string PeerName, bool Incoming, long Done, long Total, string File, string? Destination = null);
public record TransferResult(string Destination, int Files, long Bytes)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> SavedPaths { get; init; } = Array.Empty<string>();
    [System.Text.Json.Serialization.JsonIgnore] public string SenderId { get; init; } = "";
}
public record TransferStarted(string PeerId, string PeerName, bool Incoming, string? Destination, IReadOnlyList<Entry> Roots);
public record Request(string Operation, string Name, string? Code = null, TransferManifest? Manifest = null);
public record Response(bool Ok, string Message, TransferResult? Result = null);

public sealed class Identity : IDisposable
{
    public X509Certificate2 Certificate { get; }
    public string Id => Fingerprint(Certificate);
    public static string Fingerprint(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    public Identity(string pfxPath)
    {
        if (File.Exists(pfxPath)) Certificate = new X509Certificate2(File.ReadAllBytes(pfxPath), (string?)null, X509KeyStorageFlags.UserKeySet);
        else
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(pfxPath))!);
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=FileSwapper", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            File.WriteAllBytes(pfxPath, generated.Export(X509ContentType.Pfx));
            Certificate = new X509Certificate2(File.ReadAllBytes(pfxPath), (string?)null, X509KeyStorageFlags.UserKeySet);
        }
    }
    public void Dispose() => Certificate.Dispose();
}

public sealed class PairingWindow
{
    readonly object gate = new();
    string? code;
    DateTime expires;
    int attempts;
    public string Open()
    {
        lock (gate) { code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(); expires = DateTime.UtcNow.AddMinutes(2); attempts = 0; return code; }
    }
    public void Close() { lock (gate) code = null; }
    public bool IsOpen { get { lock (gate) return code != null && DateTime.UtcNow < expires && attempts < 5; } }
    public bool TryUse(string? supplied)
    {
        lock (gate)
        {
            if (code == null || DateTime.UtcNow >= expires || attempts >= 5) return false;
            attempts++;
            if (supplied == null || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(code), System.Text.Encoding.UTF8.GetBytes(supplied))) return false;
            code = null;
            return true;
        }
    }
}

public static class Wire
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public const int MaxFrame = 4 * 1024 * 1024;
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (data.Length > MaxFrame) throw new IOException("Слишком большой список файлов.");
        byte[] header = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        await stream.WriteAsync(header, token); await stream.WriteAsync(data, token); await stream.FlushAsync(token);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, token);
        int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
        if (size <= 0 || size > MaxFrame) throw new IOException("Некорректный пакет.");
        byte[] data = new byte[size]; await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new IOException("Пустой пакет.");
    }
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254);
    }
}
