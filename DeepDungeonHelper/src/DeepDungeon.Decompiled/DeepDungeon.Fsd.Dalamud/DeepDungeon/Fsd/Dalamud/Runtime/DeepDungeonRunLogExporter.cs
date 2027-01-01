#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class DeepDungeonRunLogExporter
{

    internal static readonly TimeSpan RecentWindow = TimeSpan.FromDays(3);

    public static string ExportRecentToSnapshotDirectory(string hostIdentity)
    {
        string dir=DeepDungeonRunRecorder.GetLogDirectory();
        return ExportRecent(dir,ResolveSnapshotDirectory(dir),hostIdentity,DateTime.UtcNow);
    }

    internal static string ResolveSnapshotDirectory(string logDirectory) =>
        DeepDungeonRunRecorder.GetIncidentDirectory(logDirectory);

    internal static string ExportRecent(string logDirectory,string destinationDirectory,string hostIdentity,DateTime nowUtc)
        => Export(logDirectory,destinationDirectory,hostIdentity,nowUtc,null);

    internal static string Export(string logDirectory,string destinationDirectory,string hostIdentity,DateTime nowUtc,string? selected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostIdentity);
        byte[]? diagnostics=selected==null ? TwTrace.Recent(logDirectory) : null;
        if (diagnostics!=null) Directory.CreateDirectory(logDirectory);
        if (!Directory.Exists(logDirectory)) throw new DirectoryNotFoundException("DDH");
        lock (RunLogArchive.Sync)
        {
            var cutoff=nowUtc.ToUniversalTime()-RecentWindow;
            var logs=RunLogArchive.List(logDirectory)
                .Where(file=>selected==null ? file.LastWriteTimeUtc>=cutoff :
                    string.Equals(RunLogArchive.RawName(file.Name),selected,StringComparison.OrdinalIgnoreCase))
                .Take(selected==null?2:1).ToArray();
            var incidents=new DirectoryInfo(ResolveSnapshotDirectory(logDirectory));
            FileInfo[] snapshots=selected==null && incidents.Exists
                ? incidents.EnumerateFiles("*.jsonl").Where(i=>DeepDungeonRunRecorder.IsIncidentName(i.Name) &&
                    i.LastWriteTimeUtc>=cutoff && i.Length>0 && !i.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(i=>i.LastWriteTimeUtc).Take(5).ToArray() : [];
            if (logs.Length==0 && snapshots.Length==0 && diagnostics==null) throw new FileNotFoundException("No matching DDH logs.");
            Directory.CreateDirectory(destinationDirectory);
            string prefix=SanitizeFileSegment(hostIdentity.Split('.',2)[0]);
            string floors=string.Join("_",logs.Select(log=>RunFloorLabel.Read(log).Tag)
                .Where(label=>label.Length>0).Distinct());
            string suffix=floors.Length>0 ? "-"+floors : "";
            string output=Path.Combine(destinationDirectory,$"{prefix}-运行日志-{DateTime.Now:yyyyMMdd-HHmmssfff}{suffix}.zip");
            string staging=output+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using (var stream = new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using (var zip = new ZipArchive(stream,ZipArchiveMode.Create))
                {
                    foreach (var log in logs)
                    {
                        string name=RunLogArchive.RawName(log.Name);
                        Add(zip,log,name);
                        var summary=new FileInfo(RunLogArchive.SummaryPath(log.FullName));
                        if (summary.Exists && summary.Length>0 && !summary.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            Add(zip,summary,"Items/"+Path.GetFileNameWithoutExtension(name)+".txt");
                    }
                    foreach (var item in snapshots) Add(zip,item,"Incidents/"+item.Name);
                    if (diagnostics!=null)
                    {
                        using var target=zip.CreateEntry("TW/session-ddrun.jsonl",CompressionLevel.Optimal).Open();
                        target.Write(diagnostics);
                    }
                }
                if (File.Exists(output)) output=Path.ChangeExtension(output,null)+"-"+Guid.NewGuid().ToString("N")+".zip";
                File.Move(staging,output);
                return output;
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
    }

    private static void Add(ZipArchive zip,FileInfo file,string name)
    {
        using var source = new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var target = zip.CreateEntry(name,CompressionLevel.Optimal).Open();
        if (file.Extension==".gz")
        {
            using var gzip=new GZipStream(source,CompressionMode.Decompress,true);
            gzip.CopyTo(target);
            return;
        }
        // Do not chase the active recorder forever. Limit the copy to the
        // file length seen on open and omit any partial final JSON line.
        long length=source.Length;
        byte[] buffer=new byte[65536];
        if (name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase) && length>0)
        {
            source.Position=length-1;
            if (source.ReadByte() is not (10 or 13 or 125))
            {
                while (length>0)
                {
                    int bytes=(int)Math.Min(buffer.Length,length);
                    source.Position=length-bytes;
                    source.ReadExactly(buffer,0,bytes);
                    int last=Array.LastIndexOf(buffer,(byte)10,bytes-1,bytes);
                    length-=bytes;
                    if (last>=0) { length+=last+1; break; }
                }
            }
            source.Position=0;
        }
        while(length>0)
        {
            int n=(int)Math.Min(length,buffer.Length);
            source.ReadExactly(buffer,0,n);
            target.Write(buffer,0,n);
            length-=n;
        }
    }

	private static string SanitizeFileSegment(string value)
	{
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		char[] array = value.ToCharArray();
		for (int i = 0; i < array.Length; i++)
		{
			if (Array.IndexOf(invalidFileNameChars, array[i]) >= 0)
			{
				array[i] = '_';
			}
		}
		return new string(array);
	}
}
