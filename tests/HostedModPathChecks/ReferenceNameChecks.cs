using Mono.Cecil;
using StardewModdingAPI.Framework.ModLoading;

internal static class ReferenceNameChecks
{
    public static void Run(Action<bool, string> check)
    {
        using var m = ModuleDefinition.CreateModule("Example", ModuleKind.Dll);
        var host = new TypeDefinition("World", "Box", TypeAttributes.Public);
        m.Types.Add(host);
        var item = new GenericInstanceType(host);
        item.GenericArguments.Add(m.TypeSystem.String);
        var list = new ArrayType(item, 2);
        var method = new MethodReference("Build", list, item);
        var generic = new GenericInstanceMethod(method);
        generic.GenericArguments.Add(m.TypeSystem.Int32);
        var field = new FieldReference("Quality", m.TypeSystem.Int32, item);
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public, m.TypeSystem.Void);
        var def = new FieldDefinition("Level", FieldAttributes.Public, m.TypeSystem.Int32);
        host.Methods.Add(ctor);
        host.Fields.Add(def);
        var filter = new HostedReferenceNames();
        filter.AddType(host.FullName);
        check(filter.PossibleType(host), "open definitions still use the full type map");
        check(!filter.PossibleType(item) && !filter.PossibleType(list), "known absent type shapes");
        check(filter.PossibleType(new GenericInstanceType(host)), "incomplete generic reference");
        var branch = Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret);
        foreach (object? operand in new object?[] { null, "test", 0, 42L, 1f, 2d, (byte)3, (sbyte)-1,
                     branch, new[] { branch }, new Mono.Cecil.Cil.VariableDefinition(item), new ParameterDefinition(item) })
            check(HostedReferenceNames.PlainOperand(operand), "plain instruction has no handler input");
        foreach (object operand in new object[] { field, method, generic, item, list, new CallSite(item), new object() })
            check(!HostedReferenceNames.PlainOperand(operand), "member, signature or unknown operand keeps validation");
        filter.AddType(list.FullName);
        check(filter.PossibleType(item) && filter.PossibleType(list), "nested syntax stays eligible");
        check(filter.PossibleType(new ByReferenceType(list)), "unrecognized specifications use full lookup");
        filter.AddMember("System.Void Some.Target::Create()");
        check(!filter.PossibleMember(field) && !filter.PossibleMember(method)
            && !filter.PossibleMember(generic), "unmapped method and field names");
        foreach (var x in new MemberReference[] { method, field, ctor, def, generic,
            new MethodReference("试验", m.TypeSystem.Int32, item), new MethodReference("<Main>g__Local", list, host),
            new FieldReference("Value(2)", item, host) })
        {
            var one = new HostedReferenceNames();
            one.AddMember(x.FullName);
            check(one.PossibleMember(x), "exact signature must remain eligible: " + x.FullName);
        }
        filter.AddMember(host.FullName+"::Build");
        check(filter.PossibleMember(generic), "open generic member fallback");
        filter.AddMember("World.Box::quality");
        check(!filter.PossibleMember(field), "ordinal case");
        filter.AddMember("World.Box::Alias::Quality");
        check(filter.PossibleMember(field), "ambiguous signature must not reject");
        var unknown = new HostedReferenceNames();
        unknown.AddMember("unqualified");
        check(unknown.PossibleMember(ctor), "unknown mapping syntax");
        check(new HostedReferenceNames().PossibleMember(host), "member kind outside method or field");
        var mutable = new HostedReferenceNames();
        mutable.AddMember(field.FullName);
        field.Name = "Other";
        check(!mutable.PossibleMember(field), "do not cache reference identity");
        field.Name = "Quality";
        check(mutable.PossibleMember(field), "observe current reference name");
        // Changing an element type does not change the array shape, but a matching
        // rule added later must immediately re-enable the original comparison.
        var late = new HostedReferenceNames();
        check(!late.PossibleType(list), "array before registration");
        late.AddType(list.FullName);
        check(late.PossibleType(list), "array after registration");
    }
}
