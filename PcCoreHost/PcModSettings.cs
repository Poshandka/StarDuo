#if PRECOMPILED_PC_CORE
using System.Reflection;
using System.Globalization;
using StarDuo.ModLibrary;
using StardewValley;

internal static class PcSmapi
{
    public static object? Service(string name)
    {
        var core = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")
            ?.GetType("StardewModdingAPI.Framework.SCore");
        var owner = core?.GetProperty("Instance", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        return owner == null ? null : core!.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner);
    }

    public static object? RegisteredMod(string id)
    {
        var registry = Service("ModRegistry");
        return registry?.GetType().GetMethod("Get", [typeof(string)])?.Invoke(registry, [id]);
    }
}

internal sealed class PcModSettings
{
    private readonly GmcmSettings settings;
    private static int assemblyGeneration;
    private int checkedGeneration = -1;
    private FieldInfo? instanceField, managerField;
    private readonly HashSet<string> registeredIds = new(StringComparer.OrdinalIgnoreCase);
    public bool ChestsAvailable { get; private set; }
    public bool InfoAvailable { get; private set; }
    private const string TunerType = "SDVRadiance.RadianceTunerMenu";
    private Action<string,string[]>? openTuner;
    private bool checkedTuner;
    private bool CanOpenTuner => openTuner != null && Game1.gameMode == 3 && Game1.currentLocation != null &&
        !Game1.dialogueUp && !Game1.eventUp && Game1.player is { UsingTool: false } && CompanionMenus.Current == null;
    public int TunerState
    {
        get
        {
            if (openTuner == null) return 0;
            if (IsTuner(Game1.activeClickableMenu)) return 3;
            return CanOpenTuner ? 2 : 1;
        }
    }
    internal static bool IsTuner(object? menu) => menu?.GetType().FullName == TunerType;

    static PcModSettings() =>
        AppDomain.CurrentDomain.AssemblyLoad += (_, _) => Interlocked.Increment(ref assemblyGeneration);
    public PcModSettings()
    {
        settings = new GmcmSettings(FindManager, () => Game1.gameMode == 0,
            (id,error) => Console.WriteLine("[StarDuo Mod settings] " + id + ": " + error));
    }
    private object? FindManager()
    {
        var instance = instanceField?.GetValue(null);
        return instance is null ? null : managerField?.GetValue(instance);
    }
    public void RefreshAvailability(bool includeRegisteredSettings)
    {
        int generation = Volatile.Read(ref assemblyGeneration);
        if (generation != checkedGeneration)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var name = assembly.GetName().Name;
                if (name?.EndsWith("ChestsAnywhere", StringComparison.Ordinal) == true) ChestsAvailable = true;
                else if (name == "UIInfoSuite2") InfoAvailable = true;
                else if (name == "GenericModConfigMenu")
                {
                    var type = assembly.GetType("GenericModConfigMenu.Mod");
                    instanceField = type?.GetField("instance", BindingFlags.Static | BindingFlags.Public);
                    managerField = type?.GetField("ConfigManager", BindingFlags.Instance | BindingFlags.NonPublic);
                }
            }
            checkedGeneration = generation;
        }
        // Registrations can change after launch, even when the set of assemblies is stable.
        if (includeRegisteredSettings) settings.ReadRegisteredIds(registeredIds);
        if (!checkedTuner && Game1.gameMode == 3 && Game1.currentLocation != null)
        {
            // SMAPI has finished registering commands by the time a farm is open.
            checkedTuner = true;
            var commands = PcSmapi.Service("CommandManager");
            var command = commands?.GetType().GetMethod("Get", [typeof(string)])?.Invoke(commands, ["radiance_tuner"]);
            if (command?.GetType().GetProperty("Callback")?.GetValue(command) is Action<string,string[]> callback &&
                callback.Method.Module.Assembly.GetType(TunerType) != null) openTuner = callback;
        }
    }
    internal bool OpenTuner()
    {
        if (!CanOpenTuner) return false;
        openTuner!("radiance_tuner", []);
        return IsTuner(Game1.activeClickableMenu);
    }
    public bool Available(string id) => registeredIds.Contains(id);
    public void Open(string id) => settings.Open(id);
    public bool Handle(string name,long argument)
    {
        if (!name.StartsWith("config.",StringComparison.Ordinal)) return false;
        if (name == "config.save") settings.Save(argument);
        else if (name == "config.reset") settings.Reset(argument);
        else if (name == "config.close") settings.Close(argument);
        else if (name is "config.bool.0" or "config.bool.1") settings.Set(argument,"bool",name.EndsWith('1'));
        else
        {
            int separator = name.IndexOf('/');
            if (separator < 0) return true;
            string kind = name[..separator]; string tail = name[(separator+1)..];
            if (kind == "config.text")
            {
                int slash = tail.IndexOf('/');
                if (slash > 0 && long.TryParse(tail[..slash],out long id)) settings.Set(id,"text",tail[(slash+1)..]);
            }
            else if (long.TryParse(tail,out long id))
            {
                if (kind == "config.number") settings.Set(id,"number",argument/1000000.0);
                else if (kind == "config.choice") settings.Set(id,"choice",argument);
            }
        }
        return true;
    }
    public void Publish(Action<string,object?> put)
    {
        put("modconfig.open",settings.IsOpen?1:0);put("modconfig.id",settings.UniqueID);put("modconfig.name",settings.Name);
        put("modconfig.session",settings.Session);put("modconfig.dirty",settings.Dirty?1:0);put("modconfig.error",settings.Error?1:0);
        put("modconfig.message",settings.Message);put("modconfig.canReset",settings.CanReset?1:0);
        var options = settings.IsOpen ? settings.Options() : Array.Empty<ConfigOption>();
        put("modconfig.count",options.Length);
        for (int index=0;index<options.Length;index++)
        {
            var option=options[index];string key="modconfig."+index;
            put(key+".token",option.Token);put(key+".field",option.FieldID);put(key+".name",option.Name);put(key+".tooltip",option.Tooltip);
            put(key+".page",option.Page);put(key+".kind",option.Kind);put(key+".value",option.Value);
            put(key+".minimum",option.Minimum.ToString(CultureInfo.InvariantCulture));
            put(key+".maximum",option.Maximum.ToString(CultureInfo.InvariantCulture));put(key+".step",option.Step.ToString(CultureInfo.InvariantCulture));
            put(key+".editable",option.Editable?1:0);put(key+".titleOnly",option.TitleOnly?1:0);
            put(key+".choices",option.Choices.Length);
            for(int choice=0;choice<option.Choices.Length;choice++)
            {put(key+".choice."+choice,option.Choices[choice]);put(key+".choiceLabel."+choice,option.ChoiceLabels[choice]);}
        }
    }
}
#endif
