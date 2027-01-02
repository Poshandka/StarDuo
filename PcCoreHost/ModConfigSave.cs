using System.Reflection;

// Keep GMCM's complete operation inside a single boundary. In particular, a
// failed SaveConfig must unwind past Close, but not past Game1's UI mode pop.
internal sealed class ModConfigSave
{
    private static readonly Guid Gmcm = new("567d4091-c2e8-4a12-ad8c-85234d6b25af");
    private static readonly Guid ContentPatcher = new("d26326d5-5063-4482-a4b9-474ca1d7f1b1");
    private bool saving;
    internal enum Failure { None, Write, Callback }
    internal Failure Error { get; private set; }

    internal void Bind(object label, Action<Exception> report, Action<Func<bool>, bool> submit)
    {
        var property = label.GetType().GetProperty("Callback");
        if (property?.CanWrite != true || property.GetValue(label) is not Delegate callback ||
            callback.Method.Module.ModuleVersionId != Gmcm ||
            callback.Method.DeclaringType?.FullName != "GenericModConfigMenu.Framework.SpecificModConfigMenu+<>c__DisplayClass36_0" ||
            callback.Method.Name is not ("<AddDefaultLabels>b__4" or "<AddDefaultLabels>b__5") ||
            callback.GetInvocationList().Length != 1) return;

        // GMCM 1.16.0 uses Action<Element>. Contravariance lets the host wrap
        // just the two native actions without a reference to an imported DLL.
        bool exit = callback.Method.Name == "<AddDefaultLabels>b__5";
        Action<object> guarded = element => submit(() => Invoke(callback, element, report), exit);
        if (property.PropertyType.IsInstanceOfType(guarded)) property.SetValue(label, guarded);
    }

    // GMCM 1.16 cached fields only. Never call Mod-supplied option getters,
    // formatters or labels. Keep values in this editor only, never in a report.
    private readonly List<(object Target, FieldInfo Value, string Id, object? Original)> options = new();
    private bool observed;
    internal void Observe(object? config)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        if (observed || config == null || config.GetType().Module.ModuleVersionId != Gmcm) return;
        observed = true;
        try
        {
            var all = config.GetType().GetMethod("GetAllOptions",flags)?.Invoke(config,null);
            if (all is not System.Collections.IEnumerable rows) return;
            int index = 0;
            foreach (object item in rows)
            {
                if (++index > 2048) break;
                var type = item.GetType();
                if (type.Module.ModuleVersionId != Gmcm) continue;
                while (type != null && !(type.IsGenericType && type.GetGenericTypeDefinition().FullName ==
                    "GenericModConfigMenu.Framework.ModOption.SimpleModOption`1"))
                    type = type.BaseType;
                if (type?.GetField("CachedValue",flags) is not { } field) continue;
                var cached = field.GetValue(item);
                if (cached is not (bool or int or float or string)) continue;
                string? id = type.GetProperty("FieldId",flags)?.GetValue(item) as string;
                if (string.IsNullOrEmpty(id) || Guid.TryParse(id,out _))
                {
                    // CP 2.9.1 hands GMCM a generated ID. Its name delegate
                    // captures the schema key separately from the user value.
                    id = "option-" + index;
                    if (type.GetProperty("Name",flags)?.GetValue(item) is Delegate name &&
                        name.Method.Module.ModuleVersionId == ContentPatcher &&
                        name.Method.Name == "<AddField>g__GetName|0" && name.Target is { } target &&
                        target.GetType().FullName == "ContentPatcher.Framework.GenericModConfigMenuIntegrationForContentPack+<>c__DisplayClass5_0" &&
                        target.GetType().GetField("name",flags)?.GetValue(target) is string key)
                        id = key;
                }
                options.Add((item,field,id,cached));
            }
        }
        catch (Exception ex) when (ex is MemberAccessException or TargetException or TargetInvocationException
            or ArgumentException or NotSupportedException or AmbiguousMatchException) { options.Clear(); }
    }

    internal string[] Changes(bool accept)
    {
        var changed = new List<string>();
        for (int i = 0; i < options.Count; i++)
        {
            var option = options[i];
            object? current = option.Value.GetValue(option.Target);
            if (Equals(option.Original,current)) continue;
            if (changed.Count < 12) changed.Add(option.Id);
            if (accept) options[i] = (option.Target,option.Value,option.Id,current);
        }
        return changed.ToArray();
    }

    internal bool Invoke(Delegate callback, object element, Action<Exception> report)
    {
        if (saving) return false;
        saving = true;
        Error = Failure.None;
        try
        {
            callback.DynamicInvoke(element);
            return true;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } cause
            and not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            Error = cause is IOException or UnauthorizedAccessException ? Failure.Write : Failure.Callback;
            report(cause);
            return false;
        }
        finally { saving = false; }
    }
}
