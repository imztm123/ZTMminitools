#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// Only DDH's own recorder files are managed. A user's exported ZIPs,
// renamed files, map research and incident subfolders are never candidates.
internal static class RunLogArchive
{
    internal const int Days = 7;
    internal const int MaxFiles = 100;
    internal const long MaxBytes = 1024L*1024*1024;
    private static readonly Regex Owned = new(
        @"^[0-9]{8}-[0-9]{6}-(?:[0-9a-fA-F]{32}-)?DeepDungeon(?:Idle)?-ddrun\.jsonl(?:\.gz)?$",
        RegexOptions.CultureInvariant);
    internal static readonly object Sync = new();
    private static int _scheduled;

    internal static string RawName(string name) => name.EndsWith(".gz",StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
    internal static string SummaryPath(string path) => RawName(path)+".items.txt";

    internal static FileInfo[] List(string directory,bool includeEmpty=false)
    {
        if (!Directory.Exists(directory)) return [];
        return new DirectoryInfo(directory).EnumerateFiles("*.jsonl*",SearchOption.TopDirectoryOnly)
            .Where(f=>Owned.IsMatch(f.Name))
            // Windows may cache a zero-byte directory entry until the writer closes.
            .Where(f=> { f.Refresh(); return f.Exists && !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && (includeEmpty || f.Length>0); })
            .GroupBy(f=>RawName(f.Name),StringComparer.OrdinalIgnoreCase)
            .Select(g=>g.OrderBy(f=>f.Name.Length).First())
            .OrderByDescending(f=>f.LastWriteTimeUtc).ThenByDescending(f=>f.Name,StringComparer.Ordinal).ToArray();
    }

    internal static void Queue(string directory,string active)
    {
        if (!Owned.IsMatch(Path.GetFileName(active)) || Interlocked.Exchange(ref _scheduled,1)!=0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Maintain(directory,active,DateTime.UtcNow); }
            catch (Exception e) { Warn(e); }
            finally { Volatile.Write(ref _scheduled,0); }
        });
    }

    private static void Warn(Exception e)
    {
        try { Service.Log?.Warning($"[DDH] Local log archive: {e.GetType().Name}: {e.Message}"); } catch { }
    }

    internal static void Maintain(string directory,string active,DateTime now,int maxFiles=MaxFiles,long maxBytes=MaxBytes)
    {
        if (!Directory.Exists(directory)) return;
        lock (Sync)
        {
            string live=Path.GetFullPath(active);
            var cutoff=now.AddDays(-Days);
            var recent=now.AddMinutes(-10);
            int kept=0;
            long bytes=0;
            foreach (var item in List(directory,includeEmpty:true))
            {
                if (string.Equals(item.FullName,live,StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    // Preserve a grace period for readers processing recently closed runs.
                    bool fresh=item.LastWriteTimeUtc>=recent;
                    if (item.Length==0 && item.LastWriteTimeUtc>=cutoff) continue;
                    bool expire=item.LastWriteTimeUtc<cutoff || kept>=maxFiles;
                    var file=item;
                    if (!fresh && !expire && kept>=2 && file.Extension!=".gz") file=Archive(file);
                    var summary=new FileInfo(SummaryPath(file.FullName));
                    long charge=file.Length+(summary.Exists ? summary.Length:0);
                    if (!fresh && (expire || kept>=2 && bytes+charge>maxBytes))
                    {
                        // A writer that still owns a session prevents exclusive access.
                        using (var check=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                        file.Delete();
                        if (summary.Exists && !summary.Attributes.HasFlag(FileAttributes.ReparsePoint)) summary.Delete();
                        continue;
                    }
                    bytes+=charge;
                    kept++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Warn(e);
                }
            }
        }
    }

    private static FileInfo Archive(FileInfo file)
    {
        string dest=file.FullName+".gz";
        if (File.Exists(dest)) return file;
        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using var original=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
            using (var target=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using (var gzip=new GZipStream(target,CompressionLevel.Fastest))
                original.CopyTo(gzip);
            original.Position=0;
            using (var verify=new GZipStream(File.OpenRead(temp),CompressionMode.Decompress))
                if (!SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(verify)))
                    throw new InvalidDataException("DDH archive verification failed.");
            File.SetLastWriteTimeUtc(temp,file.LastWriteTimeUtc);
            File.Move(temp,dest);
            file.Delete();
            return new FileInfo(dest);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
