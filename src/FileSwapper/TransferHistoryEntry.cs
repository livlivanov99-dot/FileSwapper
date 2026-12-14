using System;
namespace FileSwapper;
public sealed record TransferHistoryEntry(DateTime Time,string Title,string Details,string? Folder);
