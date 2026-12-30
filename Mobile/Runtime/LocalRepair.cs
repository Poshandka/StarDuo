using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StarDuo.ModManagement;

namespace SteamLab;

// Only paths and hashes from the checked build are repair sources. No directory
// walk of Documents, no Mods, no reliance on the mutable installer timestamps.
public static class LocalRepair
{
    public sealed record Result(int Retained, int MissingOriginals, int Restored, int MissingContent,
        int Installed, int Seeded, long SeedBytes, Verifier.Receipt? Updated);
    public enum Mode { Launch, Check, Rebuild, Seed }
    public static bool RequiresUpdate(Verifier.Receipt receipt,string framework) =>
        // Source-generated JSON on iOS assigns zero to 320's missing init
        // property, while the desktop serializer preserves the initializer.
        (receipt.Adapter==0 ? 1 : receipt.Adapter)!=Verifier.AdapterRevision ||
        receipt.FrameworkSha256!=Verifier.Hash(framework);

    // The revision 2 optimization and revision 3 dialogue hook are optional for existing installs. A 320
    // install can lack some original DLLs. Never relax a framework mismatch,
    // invalid content, or a future/incompatible adapter revision.
    public static bool CanDeferUpgrade(Verifier.Receipt previous, string framework, Result result) =>
        Verifier.AdapterRevision == 3 && previous.Adapter is 0 or 1 or 2 &&
        result.Updated == null && result.MissingOriginals > 0 && result.MissingContent == 0 &&
        previous.FrameworkSha256 == Verifier.Hash(framework);

    static IEnumerable<(string Name,string Hash)> Assets(string expected,int count)
    {
        using var file=typeof(Verifier).Assembly.GetManifestResourceStream("Content.sha256")
            ?? throw new InvalidDataException("未找到本版本的资源校验清单。");
        using var data=new MemoryStream();
        file.CopyTo(data);
        if(Convert.ToHexStringLower(SHA256.HashData(data.GetBuffer().AsSpan(0,(int)data.Length)))!=expected)
            throw new InvalidDataException("资源清单与本版本不符。");
        var lines=Encoding.UTF8.GetString(data.GetBuffer(),0,(int)data.Length).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length!=count) throw new InvalidDataException("资源清单不完整。");
        foreach(string line in lines)
        {
            var pair=line.Split('\0');
            if(pair.Length!=2 || !pair[0].StartsWith("Content/",StringComparison.Ordinal) ||
                pair[0].Contains('\\') || pair[0].Split('/').Any(s=>s is "" or "." or "..") || pair[1].Length!=64)
                throw new InvalidDataException("资源清单路径不符合要求。");
            yield return (pair[0],pair[1]);
        }
    }

    // Never use a hard link. The Steam downloader may subsequently write to
    // arbitrary offsets in its private partial copy.
    static bool Matches(string file,string digest)
    {
        if (!File.Exists(file)) return false;
        Verifier.Ordinary(file);
        return Verifier.Hash(file)==digest;
    }

    public static Result Run(string store, string documents, string framework, Mode mode,
        Action<string> tell, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Verifier.Ordinary(store,true);
        string current=Path.Combine(store,"current");
        Verifier.Ordinary(current);
        string key=File.ReadAllText(current);
        if(!Guid.TryParseExact(key,"N",out _))throw new InvalidDataException("本机版本记录无效。");
        string slot=Path.Combine(store,key);
        Verifier.Ordinary(slot,true);
        string runtime=Path.Combine(slot,"GameRuntime"), raw=Path.Combine(slot,"Originals");
        string game=Path.Combine(documents,"Game"), import=Path.Combine(documents,"Stardew Valley");
        string root=Directory.GetParent(store)!.FullName;
        string partial=Path.Combine(root,"partial-413150-16826371","common","Stardew Valley");
        var known=new HashSet<string>(StringComparer.Ordinal);
        foreach(string parent in new[]{root,documents,slot})
        {
            Verifier.Ordinary(parent,true);
            known.Add(parent);
        }
        bool SafeDirectory(string dir,bool create)
        {
            if(known.Contains(dir))return true;
            var parent=Path.GetDirectoryName(dir);
            if(string.IsNullOrEmpty(parent))throw new InvalidDataException("文件路径超出本地范围。");
            if(!SafeDirectory(parent,create))return false;
            if(!Directory.Exists(dir))
            {
                if(!create)return false;
                Directory.CreateDirectory(dir);
            }
            Verifier.Ordinary(dir,true);
            known.Add(dir);
            return true;
        }
        bool Valid(string from,string name,string hash) =>
            SafeDirectory(Path.GetDirectoryName(Path.Combine(from,name))!,false) && Matches(Path.Combine(from,name),hash);
        long Copy(string from,string to,string name,string hash)
        {
            string path=Path.Combine(to,name), parent=Path.GetDirectoryName(path)!;
            SafeDirectory(parent,true);
            string temp=Path.Combine(slot,".repair-"+Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(Path.Combine(from,name),temp);
                if(!Matches(temp,hash))throw new InvalidDataException("复制期间源文件已改变。");
                long bytes=new FileInfo(temp).Length;
                token.ThrowIfCancellationRequested();
                File.Move(temp,path,true);
                return bytes;
            }
            finally { if(File.Exists(temp)) File.Delete(temp); }
        }

        using var catalogue=JsonDocument.Parse(typeof(Verifier).Assembly.GetManifestResourceStream("App413150.json")!);
        var pin=catalogue.RootElement;
        if(pin.GetProperty("steamBuild").GetInt32()!=16826371)throw new InvalidDataException("版本清单已更换。");
        int retained=0,missingRaw=0,restored=0,missingAssets=0,installed=0,seeded=0;
        long seededBytes=0;
        Verifier.Receipt? updated=null;
        Result Summary()=>new(retained,missingRaw,restored,missingAssets,installed,seeded,seededBytes,updated);
        void Seed(string from,string name,string hash)
        {
            // An interrupted transfer is authoritative for its own progress.
            // Leave every nonempty partial file for the depot's chunk checks.
            string target=Path.Combine(partial,name);
            if(SafeDirectory(Path.GetDirectoryName(target)!,false) && File.Exists(target))
            {
                Verifier.Ordinary(target);
                if(new FileInfo(target).Length>0)return;
            }
            seededBytes+=Copy(from,partial,name,hash);
            seeded++;
        }

        var candidates=new[]{import,runtime,game,partial};
        foreach(var entry in pin.GetProperty("assemblies").EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            string name=entry.Name, hash=entry.Value.GetString()!;
            if(!Valid(raw,name,hash))
            {
                string? origin=candidates.FirstOrDefault(dir=>Valid(dir,name,hash));
                if(origin==null){missingRaw++;continue;}
                Copy(origin,raw,name,hash);
                retained++;
            }
            if(mode==Mode.Seed)Seed(raw,name,hash);
        }
        if(mode==Mode.Launch)return Summary();

        tell("正在逐项校验本地资源");
        int total=pin.GetProperty("contentFiles").GetInt32(), n=0;
        var backups=new[]{game,import,partial};
        foreach(var (name,hash) in Assets(pin.GetProperty("contentSHA256").GetString()!,total))
        {
            token.ThrowIfCancellationRequested();
            if(++n%256==0 || n==total)tell($"核对资源  {n} / {total}");
            if(!Valid(runtime,name,hash))
            {
                string? origin=backups.FirstOrDefault(dir=>Valid(dir,name,hash));
                if(origin==null){missingAssets++;continue;}
                Copy(origin,runtime,name,hash);
                restored++;
            }
            if(mode==Mode.Seed)Seed(runtime,name,hash);
        }
        if(mode==Mode.Seed || missingAssets>0)return Summary();
        token.ThrowIfCancellationRequested();
        string receiptFile=Path.Combine(slot,"verified.json");
        Verifier.Ordinary(receiptFile);
        var previous=JsonSerializer.Deserialize<Verifier.Receipt>(File.ReadAllBytes(receiptFile))
            ?? throw new InvalidDataException("本地记录无效。");
        if(previous.Origin is not ("offline-copy" or "steam-on-device") || previous.AppId!=413150 ||
            previous.SteamBuild!=16826371 || previous.Version!=pin.GetProperty("gameVersion").GetString())
            throw new InvalidDataException("本地版本记录不匹配。");
        bool rebuild=mode==Mode.Rebuild || RequiresUpdate(previous,framework);
        if(!rebuild)
        {
            // Trust no paths from a mutable receipt. Re-create the index from the
            // verified store if metadata, generated assemblies or symbols changed.
            string manifest=Path.Combine(slot,"GameRuntimeManifest.json");
            string marker=Path.Combine(slot,"CompiledCore.json");
            try
            {
                Verifier.Ordinary(manifest);
                Verifier.Ordinary(marker);
                using var index=JsonDocument.Parse(File.ReadAllBytes(manifest));
                using var compiled=JsonDocument.Parse(File.ReadAllBytes(marker));
                var files=index.RootElement.GetProperty("files");
                var pinned=pin.GetProperty("assemblies").EnumerateObject().Select(x=>x.Name)
                    .Where(x=>x!="MonoGame.Framework.dll").Append("SourceSymbols/Stardew Valley.pe").ToArray();
                rebuild=previous.Fingerprints==null || previous.Fingerprints.Count!=pinned.Length ||
                    compiled.RootElement.GetProperty("preparedSHA256").GetString()!=previous.Fingerprints[Verifier.Main] ||
                    index.RootElement.GetProperty("id").GetString()!=previous.IndexId ||
                    files.GetArrayLength()!=total+pinned.Length ||
                    pinned.Any(name=>!Valid(runtime,name,previous.Fingerprints[name]));
                if(!rebuild)
                {
                    var expected=Assets(pin.GetProperty("contentSHA256").GetString()!,total)
                        .ToDictionary(x=>x.Name,x=>x.Hash,StringComparer.Ordinal);
                    foreach(var name in pinned)expected.Add(name,previous.Fingerprints![name]);
                    foreach(var file in files.EnumerateArray())
                    {
                        string name=file.GetProperty("path").GetString()!;
                        if(!expected.Remove(name,out string? hash) || file.GetProperty("sha256").GetString()!=hash ||
                            file.GetProperty("bytes").GetInt64()!=new FileInfo(Path.Combine(runtime,name)).Length)
                        { rebuild=true; break; }
                    }
                }
            }
            catch(Exception e) when(e is FileNotFoundException or JsonException or KeyNotFoundException or InvalidOperationException
                or FormatException or ArgumentNullException){rebuild=true;}
        }
        if(rebuild)
        {
            if(missingRaw!=0)return Summary();
            updated=Verifier.Prepare(raw,store,framework,previous.Origin=="steam-on-device",tell,token,runtime);
            return Summary();
        }

        // Use a separate clean receipt for a requested deep check. Even files
        // with a preserved timestamp and length must be hashed on this path.
        tell("正在修复游戏运行副本");
        SafeDirectory(game,true);
        var audit=Path.Combine(slot,".audit-"+Guid.NewGuid().ToString("N"));
        try
        {
            var result=BundledRuntimeInstaller.Install(runtime,Path.Combine(slot,"GameRuntimeManifest.json"),
                game,Path.Combine(audit,"verified.json"),cancellation:token);
            installed=result.CopiedFiles;
        }
        finally { if(Directory.Exists(audit))Directory.Delete(audit,true); }
        return Summary();
    }
}
