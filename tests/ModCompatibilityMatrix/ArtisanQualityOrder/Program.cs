using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework.Content;
using Mono.Cecil;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Framework.ModLoading;
using StardewValley.GameData.Machines;

if (args.Length != 3)
    throw new ArgumentException("Expected paths to Artisan Products Copy Quality, Grains Overhull and Steam Content.");

const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
var jas = Manifest(args[0]);
if (Manifest(args[1]) != ("slimerrain.grainsoverhullcp", "1.1.11"))
    throw new InvalidDataException("Unexpected Grains Overhull fixture.");

var raw = File.ReadAllBytes(Path.Combine(args[0], "ArtisanProductsCopyQuality.dll"));
using var mod = ModuleDefinition.ReadModule(new MemoryStream(raw));
var mvid = mod.Mvid;
mod.Mvid = Guid.NewGuid();
if (ArtisanQualityCompatibility.TryApply(jas.Id, jas.Version, mod))
    throw new Exception("Unknown MVID accepted.");
mod.Mvid = mvid;
if (ArtisanQualityCompatibility.TryApply(jas.Id, "1.1.2", mod) ||
    ArtisanQualityCompatibility.TryApply("Other.Id", jas.Version, mod) ||
    !ArtisanQualityCompatibility.TryApply(jas.Id, jas.Version, mod) ||
    ArtisanQualityCompatibility.TryApply(jas.Id, jas.Version, mod))
    throw new Exception("Incorrect version, ID or repeated rewrite handling.");
using var buffer = new MemoryStream();
mod.Write(buffer);
byte[] patched = buffer.ToArray();

Replay(raw, false, "7/12 5/6 1/1 0/1");
Replay(patched, false, "12/12 6/6 1/1 0/1");
Replay(patched, true, "0/12 6/6 1/1 0/1");

static (string Id, string Version) Manifest(string directory)
{
    using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
    return (data.RootElement.GetProperty("UniqueID").GetString()!, data.RootElement.GetProperty("Version").GetString()!);
}

void Replay(byte[] bytes, bool omitKeg, string expected)
{
    // No Entry call or file-backed settings. Run the actual asset handler with
    // the author's default settings, then repeat with one disabled machine.
    var type = Assembly.Load(bytes).GetType("ArtisanProductsCopyQuality.ModEntry")!;
    var instance = (Mod)Activator.CreateInstance(type)!;
    var field = type.GetField("config", Instance)!;
    var config = Activator.CreateInstance(field.FieldType)!;
    if (omitKeg)
        ((HashSet<string>)field.FieldType.GetProperty("machinesToTarget", Instance)!.GetValue(config)!).Remove("(BC)12");
    field.SetValue(instance, config);
    var translation = Hook.Make<ITranslationHelper>(_ => null);
    var helper = Hook.Make<IModHelper>(m => m == "get_Translation" ? translation : null);
    typeof(Mod).GetProperty("Helper")!.SetValue(instance, helper);
    typeof(Mod).GetProperty("Monitor")!.SetValue(instance, Hook.Make<IMonitor>(_ => null));

    using var manager = new ContentManager(new EmptyService(), args[2]);
    var data = manager.Load<Dictionary<string, MachineData>>("Data/Machines")
        .Where(x => x.Key is "(BC)12" or "(BC)15" or "(BC)17").ToDictionary();
    data["Other"] = new() { OutputRules = [new() { OutputItem = [new() { CopyQuality = false }] }] };
    var asset = "Data/Objects";
    var nameType = typeof(Mod).Assembly.GetType("StardewModdingAPI.Framework.Content.AssetName")!;
    var info = Hook.Make<IAssetData>(method => method switch
    {
        "get_NameWithoutLocale" => Activator.CreateInstance(nameType, asset, null, null),
        "get_Data" => data,
        _ => null
    });
    var request = NewRequest(info);
    var handler = type.GetMethod("AssetRequested", Instance)!;
    var edits = (IList)typeof(AssetRequestedEventArgs).GetProperty("EditOperations", Instance)!.GetValue(request)!;
    handler.Invoke(instance, [null, request]);
    if (edits.Count != 0) throw new Exception("Editor registered on unrelated asset.");
    asset = "Data/Machines";
    handler.Invoke(instance, [null, request]);
    if (edits.Count != 1) throw new Exception("Expected a single machine editor.");
    request.Edit(_ => ReplayGrains(data));

    // SMAPI 4.5.2 GameContentManager uses stable ascending priority order.
    foreach (var edit in edits.Cast<object>().OrderBy(o => (AssetEditPriority)o.GetType().GetProperty("Priority")!.GetValue(o)!))
        ((Action<IAssetData>)edit.GetType().GetProperty("ApplyEdit")!.GetValue(edit)!)(info);

    var counts = new[] { "(BC)12", "(BC)15", "(BC)17", "Other" }
        .Select(id => data[id].OutputRules.SelectMany(rule => rule.OutputItem).ToArray())
        .Select(items => $"{items.Count(item => item.CopyQuality)}/{items.Length}");
    string actual = string.Join(" ", counts);
    Console.WriteLine($"patched={bytes == patched} omitKeg={omitKeg} CopyQuality: {actual}");
    if (actual != expected) throw new Exception($"Expected {expected}.");
}

// Replay the relevant normal-priority EditData entries, not the entire CP
// runtime. Match the tested pack settings: Oats enabled, no Cornucopia.
void ReplayGrains(Dictionary<string, MachineData> data)
{
    foreach (string file in new[] { "Keg.json", "PreservesJar.json" })
    {
        var path = Path.Combine(args[1], "data", "BigCraftables", file);
        using var contents = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var change in contents.RootElement.GetProperty("Changes").EnumerateArray())
        {
            if (change.TryGetProperty("When", out var when))
            {
                var condition = when.EnumerateObject().Single();
                bool current = condition.Name switch
                {
                    "Oats" => true,
                    "HasMod |contains=Cornucopia.MoreCrops" => false,
                    _ => throw new InvalidDataException("Unrecognized condition.")
                };
                if (current != condition.Value.GetBoolean()) continue;
            }
            var id = change.GetProperty("TargetField")[0].GetString()!;
            var rules = data[id].OutputRules;
            foreach (var entry in change.GetProperty("Entries").EnumerateObject())
            {
                string json = entry.Value.GetRawText().Replace("{{ModId}}", "slimerrain.grainsoverhullcp");
                var rule = Newtonsoft.Json.JsonConvert.DeserializeObject<MachineOutputRule>(json)!;
                int index = rules.FindIndex(x => x.Id == rule.Id);
                if (index < 0) rules.Add(rule);
                else rules[index] = rule;
            }
        }
    }
    GrainsKegChecks.Check(data, args[1]);
}

static AssetRequestedEventArgs NewRequest(IAssetInfo info)
{
    // Register through SMAPI itself; this request has no on-behalf-of pack.
    var ctor = typeof(AssetRequestedEventArgs).GetConstructors(Instance).Single();
    var signature = ctor.GetParameters()[1].ParameterType;
    var onBehalf = Expression.Lambda(signature, Expression.Default(signature.GenericTypeArguments[^1]),
        signature.GenericTypeArguments.Take(3).Select(type => Expression.Parameter(type))).Compile();
    var request = (AssetRequestedEventArgs)ctor.Invoke([info, onBehalf]);
    var metadata = typeof(Mod).Assembly.GetType("StardewModdingAPI.Framework.ModLoading.ModMetadata")!;
    typeof(AssetRequestedEventArgs).GetMethod("SetMod", Instance)!.Invoke(request, [RuntimeHelpers.GetUninitializedObject(metadata)]);
    return request;
}

public class Hook : DispatchProxy
{
    private Func<string, object?> handler = null!;
    internal static T Make<T>(Func<string, object?> fn) where T : class
    {
        var proxy = Create<T, Hook>();
        ((Hook)(object)proxy).handler = fn;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => handler(method!.Name);
}

internal sealed class EmptyService : IServiceProvider
{
    public object? GetService(Type type) => null;
}
