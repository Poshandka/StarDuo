using System.Collections;
using System.Globalization;
using System.Reflection;

namespace StarDuo.ModLibrary;

public sealed record ConfigOption(long Token, string FieldID, string Page, string Name, string Tooltip,
    string Kind, string Value, double Minimum, double Maximum, double Step, string[] Choices,
    string[] ChoiceLabels, bool TitleOnly, bool Editable);

/// <summary>Uses the real GMCM option lifecycle on the owning game thread.</summary>
public sealed class GmcmSettings
{
    private sealed record Binding(long Token, object Option, Type? ValueType, object? Original);
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly Func<object?> manager;
    private readonly Func<bool> titleScreen;
    private readonly Action<string,string>? failed;
    private object? config;
    private Binding[] bindings = Array.Empty<Binding>();
    private long token;
    private bool openedAtTitle;
    public string UniqueID { get; private set; } = "";
    public string Name { get; private set; } = "";
    public long Session { get; private set; }
    public bool IsOpen => config is not null;
    public bool Dirty { get; private set; }
    public bool Error { get; private set; }
    public string Message { get; private set; } = "";
    public bool CanReset => titleScreen() || bindings.All(binding => !Flag(binding.Option,"IsTitleScreenOnly"));

    public GmcmSettings(Func<object?> manager, Func<bool> titleScreen, Action<string,string>? failed = null)
    { this.manager = manager; this.titleScreen = titleScreen; this.failed = failed; }

    private IEnumerable<object> Configurations()
    {
        var source = manager();
        return source is null ? Array.Empty<object>() : Enumerate(Call(source,"GetAll"));
    }

    public bool Available(string id)
    {
        try { return Configurations().Any(value => Text(Get(value,"ModManifest"),"UniqueID").Equals(id,StringComparison.OrdinalIgnoreCase)); }
        catch { return false; } // Availability is not a compatibility-success claim.
    }

    public void ReadRegisteredIds(HashSet<string> destination)
    {
        destination.Clear();
        try
        {
            foreach (var configuration in Configurations())
                destination.Add(Text(Get(configuration, "ModManifest"), "UniqueID"));
        }
        catch { destination.Clear(); }
    }

    public void Open(string id)
    {
        Run(() =>
        {
            CloseCore();
            config = Configurations().FirstOrDefault(value => Text(Get(value,"ModManifest"),"UniqueID").Equals(id,StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("这个 Mod 尚未注册通用设置，或还未完成加载。");
            UniqueID = id; Name = Text(Get(config,"ModManifest"),"Name"); Session = ++token;
            openedAtTitle = titleScreen();
            var options = Enumerate(Call(config,"GetAllOptions")).ToArray();
            foreach (var option in options) Call(option,"BeforeMenuOpened");
            bindings = options.Select(option => new Binding(++token, option,
                option.GetType().GetProperty("Value",Members)?.PropertyType, Get(option,"Value"))).ToArray();
            Dirty = false; Message = "修改后点保存，按 Mod 自己的规则生效";
        });
    }

    public ConfigOption[] Options()
    {
        if (config is null) return Array.Empty<ConfigOption>();
        try
        {
            var pages = new Dictionary<object,string>();
            if (Get(config,"Pages") is IDictionary map)
                foreach (var page in map.Values)
                    if (page is not null)
                        foreach (var option in Enumerate(Get(page,"Options")))
                            pages[option] = InvokeText(Get(page,"PageTitle"));
            return bindings.Select(binding =>
            {
                var option = binding.Option; var value = Get(option,"Value");
                var choices = Enumerate(Get(option,"Choices")).Select(Format).ToArray();
                string kind = choices.Length > 0 ? "choice" : binding.ValueType == typeof(bool) ? "bool"
                    : binding.ValueType == typeof(int) || binding.ValueType == typeof(float) || binding.ValueType == typeof(double) ? "number"
                    : binding.ValueType == typeof(string) ? "text" : binding.ValueType is null ? "label" : "unsupported";
                if (kind == "number" && (Get(option,"Minimum") is null || Get(option,"Maximum") is null)) kind = "numeric-text";
                var formatChoice = Get(option,"FormatChoice") as Delegate;
                bool titleOnly = Flag(option,"IsTitleScreenOnly");
                return new ConfigOption(binding.Token,Text(option,"FieldId"),pages.TryGetValue(option,out var page) ? page : "",
                    InvokeText(Get(option,"Name")),InvokeText(Get(option,"Tooltip")),kind,Format(value),
                    Number(Get(option,"Minimum"),-1000000),Number(Get(option,"Maximum"),1000000),
                    Number(Get(option,"Interval"),binding.ValueType==typeof(int) ? 1 : 0.01),choices,
                    choices.Select(choice => formatChoice?.DynamicInvoke(choice)?.ToString() ?? choice).ToArray(),
                    titleOnly,(!titleOnly || titleScreen()) && kind is not ("unsupported" or "label"));
            }).ToArray();
        }
        catch (Exception failure) { SetError(failure); return Array.Empty<ConfigOption>(); }
    }

    public void Set(long id, string kind, object value)
    {
        Run(() =>
        {
            var binding = bindings.FirstOrDefault(item => item.Token == id);
            if (binding is null || config is null) return;
            if (Flag(binding.Option,"IsTitleScreenOnly") && !titleScreen()) throw new InvalidOperationException("此选项仅允许在标题页修改。");
            var property = binding.Option.GetType().GetProperty("Value",Members);
            if (property is null || binding.ValueType is null) return;
            object converted;
            if (kind == "choice")
            {
                var choices = Enumerate(Get(binding.Option,"Choices")).ToArray();
                int index = Convert.ToInt32(value,CultureInfo.InvariantCulture);
                if ((uint)index >= (uint)choices.Length) return;
                converted = choices[index];
            }
            else converted = binding.ValueType == typeof(int) && value is string numeric
                ? int.Parse(numeric,NumberStyles.Float,CultureInfo.InvariantCulture)
                : Convert.ChangeType(value,binding.ValueType,CultureInfo.InvariantCulture);
            if (Equals(property.GetValue(binding.Option),converted)) return;
            property.SetValue(binding.Option,converted);
            Dirty = bindings.Any(item => !Equals(Get(item.Option,"Value"),item.Original));
            Message = Dirty ? "尚未保存" : "当前没有未保存修改";
        });
    }

    public void Save(long session)
    {
        if (session != Session) return;
        Run(() =>
        {
            if (config is null) return;
            if (openedAtTitle && !titleScreen() && bindings.Any(binding => Flag(binding.Option,"IsTitleScreenOnly")
                && !Equals(Get(binding.Option,"Value"),binding.Original)))
                throw new InvalidOperationException("包含只能在标题页保存的改动，请回到标题页再保存或取消。");
            foreach (var binding in bindings) Call(binding.Option,"BeforeSave");
            Invoke(Get(config,"Save"));
            foreach (var binding in bindings) Call(binding.Option,"AfterSave");
            bindings = bindings.Select(binding => binding with { Original = Get(binding.Option,"Value") }).ToArray();
            Dirty = false; Message = "已保存，按 Mod 自己的规则生效";
        });
    }

    public void Reset(long session)
    {
        if (session != Session) return;
        Run(() =>
        {
            if (config is null) return;
            if (!CanReset) throw new InvalidOperationException("这个 Mod 含标题页专用选项，请回到标题页恢复默认。");
            foreach (var binding in bindings) Call(binding.Option,"BeforeReset");
            Invoke(Get(config,"Reset"));
            foreach (var binding in bindings) Call(binding.Option,"AfterReset");
            // GMCM's own reset path saves immediately too.
            foreach (var binding in bindings) Call(binding.Option,"BeforeSave");
            Invoke(Get(config,"Save"));
            foreach (var binding in bindings) Call(binding.Option,"AfterSave");
            bindings = bindings.Select(binding => binding with { Original = Get(binding.Option,"Value") }).ToArray();
            Dirty = false; Message = "已恢复默认并保存";
        });
    }

    public void Close(long session)
    {
        if (session == Session) Run(CloseCore);
    }
    private void CloseCore()
    {
        foreach (var binding in bindings) Call(binding.Option,"BeforeMenuClosed");
        config = null; bindings = Array.Empty<Binding>(); Dirty = false;
    }
    private void Run(Action work)
    {
        try { Error = false; work(); }
        catch (Exception failure) { SetError(failure); }
    }
    private void SetError(Exception failure)
    {
        while (failure is TargetInvocationException { InnerException: { } inner }) failure = inner;
        Error = true; Message = failure.Message;
        failed?.Invoke(UniqueID,failure.ToString());
    }
    private static IEnumerable<object> Enumerate(object? value) => value is IEnumerable items ? items.Cast<object>() : Enumerable.Empty<object>();
    private static object? Get(object? target,string name) => target?.GetType().GetProperty(name,Members)?.GetValue(target)
        ?? target?.GetType().GetField(name,Members)?.GetValue(target);
    private static object? Call(object target,string name) => target.GetType().GetMethod(name,Members,Type.EmptyTypes)?.Invoke(target,null);
    private static void Invoke(object? value) { if (value is Delegate callback) callback.DynamicInvoke(); }
    private static string InvokeText(object? value) => value is Delegate callback ? callback.DynamicInvoke()?.ToString() ?? "" : value?.ToString() ?? "";
    private static string Text(object? value,string name) => Get(value,name)?.ToString() ?? "";
    private static bool Flag(object target,string name) => Get(target,name) is true;
    private static string Format(object? value) => Convert.ToString(value,CultureInfo.InvariantCulture) ?? "";
    private static double Number(object? value,double fallback) => value is null ? fallback : Convert.ToDouble(value,CultureInfo.InvariantCulture);
}
