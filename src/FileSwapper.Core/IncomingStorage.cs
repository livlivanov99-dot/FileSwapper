using System.Security.Cryptography;
using System.Text;
namespace FileSwapper.Core;
public static class IncomingStorage
{
    public static string Root(string destination)
    {
        string local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FileSwapper","Incoming");
        string Volume(string path){var full=Path.GetFullPath(path);if(full.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))full=@"\\"+full[8..];else if(full.StartsWith(@"\\?\",StringComparison.OrdinalIgnoreCase))full=full[4..];return Path.GetPathRoot(full)!;}
        if(string.Equals(Volume(local),Volume(destination),StringComparison.OrdinalIgnoreCase))return local;
        string user=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName+"\\"+Environment.UserName)))[..16];
        return Path.Combine(Volume(destination),".FileSwapperCache-"+user);
    }
    public static string Create(string destination,long bytes)
    {
        string root=Root(destination);Directory.CreateDirectory(root);FileSafety.EnsureNoLinks(root);
        File.SetAttributes(root,File.GetAttributes(root)|FileAttributes.Hidden);
        DestinationStorage.EnsureCapacity(root,bytes);
        string stage=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);return stage;
    }
}
