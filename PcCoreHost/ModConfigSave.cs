using System.Reflection;

// Keep GMCM's complete operation inside a single boundary. In particular, a
// failed SaveConfig must unwind past Close, but not past Game1's UI mode pop.
internal sealed class ModConfigSave
{
    private bool saving;
    internal enum Failure { None, Write, Callback }
    internal Failure Error { get; private set; }

    internal void Bind(object label, Action<Exception> report, Action saved)
    {
        var property = label.GetType().GetProperty("Callback");
        if (property?.CanWrite != true || property.GetValue(label) is not Delegate callback ||
            callback.Method.Module.ModuleVersionId != new Guid("567d4091-c2e8-4a12-ad8c-85234d6b25af") ||
            callback.Method.DeclaringType?.FullName != "GenericModConfigMenu.Framework.SpecificModConfigMenu+<>c__DisplayClass36_0" ||
            callback.Method.Name is not ("<AddDefaultLabels>b__4" or "<AddDefaultLabels>b__5") ||
            callback.GetInvocationList().Length != 1) return;

        // GMCM 1.16.0 uses Action<Element>. Contravariance lets the host wrap
        // just the two native actions without a reference to an imported DLL.
        Action<object> guarded = element =>
        {
            if (Invoke(callback, element, report)) saved();
        };
        if (property.PropertyType.IsInstanceOfType(guarded)) property.SetValue(label, guarded);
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
