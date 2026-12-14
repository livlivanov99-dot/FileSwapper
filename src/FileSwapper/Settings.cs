using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FileSwapper.Core;
using Microsoft.Win32;

namespace FileSwapper;
public sealed class Settings
{
    public string Name { get; set; } = Environment.MachineName;

    public bool Animations { get; set; } = true;
    public bool WindowAnimations { get; set; }
    public string GlowColor { get; set; } = "#46D7FF";
    public bool ReceiveSoundEnabled { get; set; } = true;
    public string ReceiveSoundId { get; set; } = ReceiveSounds.DefaultId;
    public bool Autonomous { get; set; }
    public bool FieldPaused {get;set;}
    public List<Peer> FieldPeers {get;set;}=new();
    public List<TransferHistoryEntry> FieldHistory {get;set;}=new();
    public List<Peer> PeersFor(bool field)=>field?FieldPeers:Peers;
    public List<TransferHistoryEntry> HistoryFor(bool field)=>field?FieldHistory:TransferHistory;
    public List<string> DirectDevices { get; set; } = new();
    public List<TransferHistoryEntry> TransferHistory { get; set; } = new();
    public List<Peer> Peers { get; set; } = new();
    public static string DirectoryPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileSwapper");
    public static Settings Load()
    {
        Directory.CreateDirectory(DirectoryPath);
        try
        {
            var result = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(DirectoryPath, "settings.json")));
            if (result == null || string.IsNullOrWhiteSpace(result.Name) || result.Peers == null) throw new JsonException();
            result.Name=result.Name.Trim();if(result.Name.Length>64)result.Name=result.Name[..64];
            result.ReceiveSoundId=ReceiveSounds.Normalize(result.ReceiveSoundId);
            result.FieldPeers=(result.FieldPeers??new()).Where(p=>p!=null&&!string.IsNullOrWhiteSpace(p.Id)).DistinctBy(p=>p.Id,StringComparer.OrdinalIgnoreCase).Select(p=>p with{Side=p.Side is "Left" or "Right" or "Top" or "Bottom"?p.Side:"Right"}).ToList();
            result.FieldHistory=(result.FieldHistory??new()).Where(p=>p!=null).TakeLast(10).ToList();
            result.DirectDevices=(result.DirectDevices??new()).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().Take(32).ToList();
            result.Peers=result.Peers.Where(p=>p!=null&&!string.IsNullOrWhiteSpace(p.Id)).DistinctBy(p=>p.Id,StringComparer.OrdinalIgnoreCase).Select(p=>p with{Side=p.Side is "Left" or "Right" or "Top" or "Bottom"?p.Side:"Right",Name=string.IsNullOrWhiteSpace(p.Name)?"Компьютер":p.Name,Port=p.Port is >0 and <=65535?p.Port:45833,Address=p.Address??""}).ToList();
            result.TransferHistory ??= new();
            result.TransferHistory=result.TransferHistory.Where(entry=>entry!=null&&!string.IsNullOrWhiteSpace(entry.Title)).ToList();
            if(result.TransferHistory.Count>10)result.TransferHistory=result.TransferHistory.GetRange(result.TransferHistory.Count-10,10);
            return result;
        }
        catch (FileNotFoundException) { return new(); }
        catch (JsonException) { File.Copy(Path.Combine(DirectoryPath, "settings.json"), Path.Combine(DirectoryPath, "settings.corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"), true); return new(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, "settings.json"), temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); File.Move(temp, path, true);
    }
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool AutoStart
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue("FileSwapper") is string; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("FileSwapper", "\"" + Environment.ProcessPath + "\" --tray"); else key.DeleteValue("FileSwapper", false);
        }
    }
}
