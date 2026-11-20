using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace StarDuo.ModManagement;

public static class GameResourceInstaller
{
    public const string GameVersion="1.6.15";
    public static bool IsInstalled(string gameRoot)=>File.Exists(Path.Combine(gameRoot,"Content","Maps","Farm.xnb"));
    public static void Install(string archivePath,string gameRoot,IProgress<double>? progress=null)
    {
        var root=Path.GetFullPath(gameRoot);
        Directory.CreateDirectory(root);
        string temporary=Path.Combine(Path.GetDirectoryName(root)!,"ResourceImport-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            using var archive=ZipFile.OpenRead(archivePath);
            var metadata=archive.GetEntry("starduo-resources.json")??throw new InvalidDataException("请选择 StarDuo PC 资源包。");
            if(metadata.Length>8*1024*1024)throw new InvalidDataException("Resource manifest is too large.");
            using var stream=metadata.Open();var manifest=JsonSerializer.Deserialize<Manifest>(stream)??throw new InvalidDataException("Resource manifest is invalid.");
            if(manifest.Format!="starduo-pc-resources"||manifest.GameVersion!=GameVersion||manifest.Files.Length is 0 or >20000)
                throw new InvalidDataException("资源包版本不匹配，需要 PC 1.6.15 资源。");
            var expected=manifest.Files.ToDictionary(file=>file.Path,StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0,done=0;
            foreach(var file in manifest.Files)
            {if(file.Bytes<0||file.Bytes>512L*1024*1024)throw new InvalidDataException("Invalid resource size.");total=checked(total+file.Bytes);}
            if(total>2L*1024*1024*1024)throw new InvalidDataException("Resource archive is too large.");
            foreach(var entry in archive.Entries)
            {
                if(entry.FullName==metadata.FullName)continue;
                if(entry.FullName.EndsWith('/'))continue;
                var name=entry.FullName;
                if(!name.StartsWith("Content/",StringComparison.Ordinal)||name.Contains('\\')||name.Contains(':')||name.Split('/').Any(part=>part is ".." or "." or "")
                   ||((entry.ExternalAttributes>>16)&0xf000)==0xa000||!seen.Add(name)||!expected.TryGetValue(name,out var record)||record.Bytes!=entry.Length)
                    throw new InvalidDataException("The resource archive contains an invalid entry.");
                var path=Path.GetFullPath(Path.Combine(temporary,name));
                if(!path.StartsWith(temporary+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw new InvalidDataException("Invalid resource path.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using(var source=entry.Open())using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                {
                    var buffer=new byte[81920];long copied=0;int count;
                    while((count=source.Read(buffer))>0)
                    {copied+=count;if(copied>record.Bytes)throw new InvalidDataException("Resource entry exceeds its declared size.");output.Write(buffer,0,count);}
                    if(copied!=record.Bytes)throw new InvalidDataException("Resource entry is truncated.");
                }
                using(var file=File.OpenRead(path))
                using(var hash=SHA256.Create())
                    if(!Convert.ToHexString(hash.ComputeHash(file)).Equals(record.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("资源包校验失败，请重新选择完整文件。");
                done+=record.Bytes;progress?.Report((double)done/Math.Max(1,total));
            }
            if(seen.Count!=expected.Count||!IsInstalled(temporary))throw new InvalidDataException("资源包不完整。");
            string destination=Path.Combine(root,"Content");
            string? previous=null;
            if(Directory.Exists(destination))
            {
                string backup=Path.Combine(Path.GetDirectoryName(root)!,"ResourceBackups",DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffff"));
                Directory.CreateDirectory(backup);previous=Path.Combine(backup,"Content");Directory.Move(destination,previous);
            }
            try {Directory.Move(Path.Combine(temporary,"Content"),destination);}
            catch {if(previous!=null&&!Directory.Exists(destination))Directory.Move(previous,destination);throw;}
        }
        finally {if(Directory.Exists(temporary))Directory.Delete(temporary,true);}
    }
    public sealed record ResourceFile(string Path,long Bytes,string Sha256);
    public sealed record Manifest(string Format,string GameVersion,ResourceFile[] Files);
}
