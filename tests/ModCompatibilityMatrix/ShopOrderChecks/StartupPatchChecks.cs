using Mono.Cecil;
using Mono.Cecil.Cil;
using C = StardewModdingAPI.Framework.ModLoading.HostedPackCompatibility;

internal static class StartupPatchChecks
{
    // Read caller-supplied copies. Round-trip the in-memory module, never write a Mod file.
    internal static void Run(string discoPath, string betasPath)
    {
        using var disco = ModuleDefinition.ReadModule(discoPath);
        using var betas = ModuleDefinition.ReadModule(betasPath);
        const string id = "mushymato.DISCO";
        var known = disco.Mvid;
        disco.Mvid = Guid.Empty;
        if (C.Prepare(id, "1.1.2", disco)) throw new Exception("Unexpected sprite build");
        disco.Mvid = known;
        Check(disco, id, "1.1.2", m =>
        {
            var methods = m.GetType("DynamicItemSpriteCompositor.Framework.DynamicMethods").Methods;
            foreach (string name in new[] { "MakeFieldGetter", "MakeFieldSetter" })
            {
                var ctor = methods.Single(a => a.Name == name).Body.Instructions.Single(i =>
                    i.OpCode == OpCodes.Newobj && i.Operand is MethodReference { DeclaringType.FullName: "System.Reflection.Emit.DynamicMethod" });
                if (ctor.Operand is not MethodReference { Parameters.Count: 4 } ||
                    ctor.Previous.Operand is not MethodReference { Name: "GetTypeFromHandle" } ||
                    ctor.Previous.Previous.Operand is not GenericParameter { Position: 0 })
                    throw new Exception("Missing declaring type in " + name);
            }
        });
        Check(betas, "Spiderbuttons.BETAS", "3.6.0", m =>
        {
            var entry = m.GetType("BETAS.BETAS").Methods.Single(a => a.Name == "Entry").Body.Instructions;
            if (entry.Any(i => i.Operand is MemberReference { DeclaringType.FullName: "StardewModdingAPI.Framework.SCore" }))
                throw new Exception("Remaining inaccessible core access");
            var calls = m.GetTypes().SelectMany(t => t.Methods.Where(a => a.HasBody))
                .SelectMany(a => a.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>().ToArray();
            if (calls.Any(a => a.DeclaringType.FullName is "StardewModdingAPI.Framework.ModRegistry"
                or "StardewModdingAPI.Framework.IModMetadata" or "Pathoschild.Stardew.Common.Commands.GenericCommandHandler"))
                throw new Exception("Remaining direct call on internal type");
            foreach (string helper in new[] { nameof(C.FindMetadata), nameof(C.AllMetadata), nameof(C.ReadMod),
                nameof(C.ReadMonitor), nameof(C.ReadPack), nameof(C.ReadJsonHelper), nameof(C.HandleCommand) })
                if (!calls.Any(a => a.Name == helper && a.DeclaringType.FullName == typeof(C).FullName))
                    throw new Exception("Missing BETAS accessor " + helper);
            var branches = new[] { "BETAS.Triggers.ForgeUsed", "BETAS.Triggers.ItemSold" }
                .SelectMany(t => m.GetType(t).Methods.Where(v => v.HasBody))
                .SelectMany(v => v.Body.Instructions)
                .Count(i => i.Operand is MethodReference { Name: nameof(C.ReadPlatform) });
            if (branches != 3) throw new Exception("Missing platform check");
            var transpiler = m.GetType("BETAS.Triggers.MonsterKilled").Methods.Single(a => a.Name == "Transpiler");
            if (transpiler.Body.Instructions.Count(i => i.Operand is MethodReference { Name: nameof(C.AppendDeathTrigger) }) != 1)
                throw new Exception("Missing trigger fix");
        });
        Console.WriteLine("PASS startup identity, accessor owners, registry, trigger tail and idempotency");
    }

    private static void Check(ModuleDefinition input, string id, string version, Action<ModuleDefinition> verify)
    {
        if (C.Prepare("unknown", version, input) || C.Prepare(id, "0.0.1", input)
            || !C.Prepare(id, version, input) || C.Prepare(id, version, input))
            throw new Exception("Unexpected startup rewrite for " + id);
        using var bytes = new MemoryStream();
        input.Write(bytes);
        bytes.Position = 0;
        using var copy = ModuleDefinition.ReadModule(bytes);
        verify(copy);
    }
}
