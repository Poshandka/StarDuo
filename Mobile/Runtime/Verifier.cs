using System.Diagnostics;
using StarDuo.ModManagement;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteamLab;

// Only process data in our private sandbox. Originals are never patched in place.
public static class Verifier
{
    public const string Main = "Stardew Valley.dll";
    public static string Hash(string path)
    {
        using var file=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    // The verified launch tree and receipt are immutable. The optional
    // derivative lives outside the game, is rebuilt from verified bytes, and
    // has a real file location for SMAPI. A cache hit still checks every byte.
    [System.Diagnostics.CodeAnalysis.DynamicDependency(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods,
        typeof(StarDuo.ModRuntime.IPlainTile))]
    public static string MapReader(string game, string cache, string expectedHash)
    {
        string source = Path.Combine(game, "xTile.dll");
        if (Environment.GetEnvironmentVariable("STARDUO_EAGER_TMX") == "1")
            return source;
        try
        {
            Ordinary(source);
            var bytes = File.ReadAllBytes(source);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != expectedHash)
                throw new InvalidDataException("地图组件校验失败。");
            var candidate = TmxIdentity.DeviceImage(bytes);
            if (candidate == null) return source;
            Directory.CreateDirectory(cache);
            Ordinary(cache, true);
            string dir = Path.Combine(cache, "MapReader");
            Directory.CreateDirectory(dir);
            Ordinary(dir, true);
            var path = Path.Combine(dir, "xTile.dll");
            if (File.Exists(path))
            {
                Ordinary(path);
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(candidate)) return path;
            }
            string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    fs.Write(candidate);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            return path;
        }
        catch (InvalidDataException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
                                  Mono.Cecil.AssemblyResolutionException or NotSupportedException)
        {
            return source;
        }
    }

    internal static void Ordinary(string path, bool directory=false)
    {
        var attrs=File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint)!=0 || ((attrs & FileAttributes.Directory)!=0)!=directory)
            throw new InvalidDataException("路径类型不符合要求，拒绝链接。");
    }

    static IEnumerable<string> Walk(string folder,int depth=0)
    {
        Ordinary(folder,true);
        if (depth>18) throw new InvalidDataException("资源目录层级异常。");
        foreach (var item in Directory.EnumerateFileSystemEntries(folder))
        {
            if (Path.GetFileName(item) is ".DS_Store" or "Thumbs.db") continue;
            if ((File.GetAttributes(item)&FileAttributes.Directory)!=0)
            {
                foreach (var child in Walk(item,depth+1)) yield return child;
            }
            else { Ordinary(item); yield return item; }
        }
    }

    public sealed record Receipt(string Origin, int AppId,int SteamBuild, string Version,
        int Files,int Assemblies,long ContentBytes,string ContentSha256,
        int GameMethods, int Xml, int DataHooks,int TileHooks,int FrameworkChecks,
        string FrameworkSha256, string XmlComparisonSha256, string IndexId, Dictionary<string,string> Fingerprints,
        long VerifyMs,long PrepareMs, bool DynamicCodeCompiled)
    {
        // 320 used this adapter without an explicit version field.
        public int Adapter { get; init; } = 1;
    }
    // Rebuild the prepared DLL from verified local originals on first launch
    // after the portable core gained the audited debris and menu paths.
    public const int AdapterRevision = 4;
    public static Receipt Prepare(string source,string store,string framework,bool steam,
        Action<string> tell,CancellationToken cancel,string? verifiedRuntime=null)
    {
        string origin=steam ? "steam-on-device" : "offline-copy";
        var elapsed=Stopwatch.StartNew();
        using var catalog=JsonDocument.Parse(typeof(Verifier).Assembly.GetManifestResourceStream("App413150.json")!);
        var pin=catalog.RootElement;
        int total=pin.GetProperty("contentFiles").GetInt32();
        var gameBuild=pin.GetProperty("steamBuild").GetInt32();
        if (gameBuild!=16826371) throw new InvalidDataException("需要更新版本清单。");
        var id=Guid.NewGuid().ToString("N");
        string stage=Path.Combine(store,".pending-"+id);
        string input=Path.Combine(stage,"GameInputs");
        string runtime=Path.Combine(stage,"GameRuntime");
        string contentRoot=verifiedRuntime ?? source;
        string content=Path.Combine(contentRoot,"Content");
        if (!Directory.Exists(source)) throw new InvalidDataException("没有本地样本，请先下载或放入原版 Steam 文件夹。");
        Ordinary(source,true);
        Ordinary(contentRoot,true);
        Directory.CreateDirectory(input);Directory.CreateDirectory(runtime);
        try
        {
            tell("核对 11 个原版程序集");
            int assemblies=0;
            foreach (var entry in pin.GetProperty("assemblies").EnumerateObject())
            {
                cancel.ThrowIfCancellationRequested();
                string file=Path.Combine(source,entry.Name);
                if (!File.Exists(file)) throw new InvalidDataException("缺少 "+entry.Name);
                Ordinary(file);
                string copy=Path.Combine(input,entry.Name);
                File.Copy(file,copy);
                if(Hash(copy)!=entry.Value.GetString()) throw new InvalidDataException("版本或内容不匹配  "+entry.Name);
                assemblies++;
            }
            if (!Directory.Exists(content)) throw new InvalidDataException("缺少 Content 文件夹。");
            var files=Walk(content).Take(total+1).Order(StringComparer.Ordinal).ToArray();
            if(files.Length!=total) throw new InvalidDataException("Content 文件数不符，应有 "+total+" 个。");
            using var tree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long bytes=0;
            int n=0;
            foreach (var file in files)
            {
                cancel.ThrowIfCancellationRequested();
                string rel=Path.GetRelativePath(contentRoot,file);
                string copy=Path.Combine(runtime,rel);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file,copy);
                bytes+=new FileInfo(copy).Length;
                tree.AppendData(Encoding.UTF8.GetBytes(rel+"\0"+Hash(copy)+"\n"));
                if (++n%256==0 || n==total) tell($"核对资源  {n} / {total}");
            }
            string digest=Convert.ToHexStringLower(tree.GetHashAndReset());
            if (digest!=pin.GetProperty("contentSHA256").GetString())
                throw new InvalidDataException("资源校验失败，请核对完整的原版 Content。");
            var verified=elapsed.ElapsedMilliseconds;
            var report=new Dictionary<string,string>();
            string In(string name)=>Path.Combine(input,name);
            string Out(string name)=>Path.Combine(runtime,name);
            int Step(string title,string action,string from,string to,string field)
            {
                cancel.ThrowIfCancellationRequested();
                tell(title);
                var log=new StringWriter();
                if (EmbeddedTool.Run([action,from,to],log)!=0)
                    throw new InvalidDataException("未通过  "+title);
                using var json=JsonDocument.Parse(log.ToString());
                var count=json.RootElement.GetProperty(field).GetInt32();
                if (count<=0) throw new InvalidDataException("没有命中  "+title);
                return count;
            }
            Directory.CreateDirectory(Out("SourceSymbols"));
            Step("整理调试符号","source-symbols",In(Main),Out("SourceSymbols/Stardew Valley.pe"),"SourceSymbolBytes");
            int methods=Step("转换游戏方法","instrument",In(Main),In("instrumented.dll"),"Prepared");
            // Mirror the portable builder when no owner-specific serializer assembly is present.
            // Compare the XML pass separately, then discard it with GameInputs. Never install
            // constructors pointing at a serializer we do not have.
            int xml=Step("对照存档接口","prepared-xml",In("instrumented.dll"),In("xml-comparison.dll"),"PreparedXmlConstructors");
            string xmlHash=Hash(In("xml-comparison.dll"));
            File.Move(In("instrumented.dll"),Out(Main));
            const string data="StardewValley.GameData.dll";
            int hooks=Step("转换数据接口","data-hooks",In(data),Out(data),"Prepared");
            int tiles=Step("转换地图绘制接口","portable-tile-hooks",In("xTile.dll"),Out("xTile.dll"),"Prepared");
            int checkedRefs=Step("核对 iOS 图形框架","audit",Out(Main),framework,"Checked");
            foreach (var entry in pin.GetProperty("assemblies").EnumerateObject())
            {
                if (entry.Name=="MonoGame.Framework.dll") continue;
                if(!File.Exists(Out(entry.Name))) File.Copy(In(entry.Name),Out(entry.Name));
                report.Add(entry.Name,Hash(Out(entry.Name)));
            }
            report.Add("SourceSymbols/Stardew Valley.pe",Hash(Out("SourceSymbols/Stardew Valley.pe")));
            cancel.ThrowIfCancellationRequested();
            tell("生成并核对本地运行目录索引");
            var index=BundledRuntimeInstaller.CreateIndex(runtime);
            if (index.Files.Length!=n+report.Count || index.Files.Any(entry=>
                !entry.Path.StartsWith("Content/",StringComparison.Ordinal) &&
                (!report.TryGetValue(entry.Path,out var h) || h!=entry.Sha256)))
                throw new InvalidDataException("运行目录索引与适配产物不匹配。");
            using(var finalTree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                foreach(var entry in index.Files.Where(f=>f.Path.StartsWith("Content/",StringComparison.Ordinal)))
                    finalTree.AppendData(Encoding.UTF8.GetBytes(entry.Path+"\0"+entry.Sha256+"\n"));
                if(Convert.ToHexStringLower(finalTree.GetHashAndReset())!=digest)
                    throw new InvalidDataException("适配期间资源已变化。");
            }
            BundledRuntimeInstaller.WriteIndex(Path.Combine(stage,"GameRuntimeManifest.json"),index);
            File.WriteAllText(Path.Combine(stage,"CompiledCore.json"),JsonSerializer.Serialize(new {preparedSHA256=report[Main]}));
            var result=new Receipt(origin,413150,gameBuild,pin.GetProperty("gameVersion").GetString()!,
                n,assemblies,bytes,digest,methods,xml,hooks,tiles,checkedRefs,Hash(framework),xmlHash,index.Id,report,
                verified,elapsed.ElapsedMilliseconds-verified,RuntimeFeature.IsDynamicCodeCompiled) { Adapter=AdapterRevision };
            // Keep only the pinned originals, never generated intermediary code.
            // Publish them with the receipt in the very same atomic slot switch.
            string retained=Directory.CreateDirectory(Path.Combine(stage,"Originals")).FullName;
            foreach (var entry in pin.GetProperty("assemblies").EnumerateObject())
            {
                if (Hash(In(entry.Name))!=entry.Value.GetString())
                    throw new InvalidDataException("适配期间原件发生变化。");
                File.Move(In(entry.Name),Path.Combine(retained,entry.Name));
            }
            Directory.Delete(input,true);
            File.WriteAllText(Path.Combine(stage,"verified.json"),JsonSerializer.Serialize(result));
            cancel.ThrowIfCancellationRequested();
            string done=Path.Combine(store,id);
            Directory.Move(stage,done);
            string marker=Path.Combine(store,".current-"+id);
            File.WriteAllText(marker,id);
            File.Move(marker,Path.Combine(store,"current"),true);
            return result;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
}
