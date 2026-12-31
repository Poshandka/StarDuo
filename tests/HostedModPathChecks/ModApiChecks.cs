using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using System.Diagnostics;

internal static class ModApiChecks
{
    private static void CheckKnownTargets(Action<bool, string> check)
    {
        // Automate has no local declaration for these external postfixes.
        const string ns = "Pathoschild.Stardew.Automate";
        foreach (string machineName in new[] { "Framework.Machines.DataBasedObjectMachine", "Framework.Machines.Objects.CrabPotMachine", "TrackedItem" })
        {
            using var automate = AssemblyDefinition.CreateAssembly(new("Automate", new Version(2, 6, 1)), "Automate.dll", ModuleKind.Dll);
            var input = automate.MainModule;
            input.Mvid = new Guid("0b9efb57-e7cf-4217-a7e6-70c6e8aa88fd");
            string name = ns + "." + machineName;
            int dot = name.LastIndexOf('.');
            var machineOwner = new TypeDefinition(name[..dot], name[(dot + 1)..], TypeAttributes.Public, input.TypeSystem.Object);
            input.Types.Add(machineOwner);
            bool take = machineName == "TrackedItem";
            var returns = new TypeDefinition(take ? "StardewValley" : ns, take ? "Item" : "ITrackedStack",
                TypeAttributes.Public, input.TypeSystem.Object);
            input.Types.Add(returns);
            var method = new MethodDefinition(take ? "Take" : "GetOutput", MethodAttributes.Public, returns);
            machineOwner.Methods.Add(method);
            if (take) method.Parameters.Add(new ParameterDefinition(input.TypeSystem.Int32));
            method.Body.GetILProcessor().Emit(OpCodes.Ldnull);
            method.Body.GetILProcessor().Emit(OpCodes.Ret);
            Verify(input, "Pathoschild.Automate", "2.6.1", method);
        }

        // Optional real builds exercise the same pins, nested types and
        // overload selection as SMAPI. Don't require any Mod in source.
        void CheckExternal(string key, string id, string version, params (string type, string name, int args)[] sites)
        {
            if (Environment.GetEnvironmentVariable(key) is not { Length: > 0 } path) return;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
            foreach (string variable in new[] { "STARDUO_TEST_STEAM_REFS", "STARDUO_TEST_SMAPI_REFS" })
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } refs)
                    resolver.AddSearchDirectory(refs);
            using var input = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
            var expected = sites.Select(site => input.GetType(site.type).Methods.Single(m =>
                m.Name == site.name && m.Parameters.Count == site.args)).ToArray();
            bool Prepared(MethodDefinition method) => method.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute");
            HostedHarmonyCompatibility.Prepare(input, id, "0.0.1");
            check(!expected.Any(Prepared), id + " cross-Mod targets gated by version");
            HostedHarmonyCompatibility.Prepare(input, id, version);
            check(expected.All(Prepared) && HostedHarmonyCompatibility.Prepare(input, id, version) == 0,
                id + " real cross-Mod targets prepared once");
            if (id == "Esca.FarmTypeManager")
                check(!expected[0].DeclaringType.Methods.Any(m => m.Name == "SpawnForage" &&
                    m.Parameters.Count != 4 && Prepared(m)), "leave saved-object forage overload alone");
            using var stream = new MemoryStream();
            input.Write(stream);
        }
        CheckExternal("STARDUO_TEST_FTM_DLL", "Esca.FarmTypeManager", "1.26.1",
            ("FarmTypeManager.ModEntry/Utility", "SpawnForage", 4));
        CheckExternal("STARDUO_TEST_TRACTOR_DLL", "Pathoschild.TractorMod", "4.24.4",
            ("Pathoschild.Stardew.TractorMod.Framework.TractorManager", "UpdateAttachmentEffects", 0),
            ("Pathoschild.Stardew.TractorMod.Framework.Attachments.SeedAttachment", "Apply", 7));
        CheckExternal("STARDUO_TEST_AUTOMATE_DLL", "Pathoschild.Automate", "2.6.1",
            (ns + ".Framework.Machines.DataBasedObjectMachine", "GetOutput", 0),
            (ns + ".Framework.Machines.Objects.CrabPotMachine", "GetOutput", 0),
            (ns + ".TrackedItem", "Take", 1));

        // GMCM itself doesn't reference Harmony. The name translation Mod
        // finds its getter only after both assemblies have been loaded.
        using var gmcm = AssemblyDefinition.CreateAssembly(new("GenericModConfigMenu", new Version(1, 16, 0, 0)),
            "GenericModConfigMenu.dll", ModuleKind.Dll);
        var module = gmcm.MainModule;
        module.Mvid = new Guid("567d4091-c2e8-4a12-ad8c-85234d6b25af");
        var config = new TypeDefinition("GenericModConfigMenu.Framework", "ModConfig", TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(config);
        var getter = new MethodDefinition("get_ModName", MethodAttributes.Public | MethodAttributes.SpecialName, module.TypeSystem.String);
        config.Methods.Add(getter);
        config.Properties.Add(new PropertyDefinition("ModName", PropertyAttributes.None, module.TypeSystem.String) { GetMethod = getter });
        getter.Body.GetILProcessor().Emit(OpCodes.Ldstr, "Untranslated");
        getter.Body.GetILProcessor().Emit(OpCodes.Ret);
        Verify(module, "spacechase0.GenericModConfigMenu", "1.16.0", getter);

        check(HostedModTab.Label("original") == "original", "standalone suite label");
        AppContext.SetData("StarDuo.ModTabLabel",(Func<string,string>)(_ => "Mod选项"));
        try
        {
            check(HostedModTab.Label("original") == "Mod选项", "shared hammer tooltip");
            if (Environment.GetEnvironmentVariable("STARDUO_TEST_SUITE_DLL") is { Length: > 0 } path)
            {
                using var suite = ModuleDefinition.ReadModule(path);
                var body = suite.GetType("UIInfoSuite2.Options.ModOptionsPageHandler").Methods
                    .Single(m => m.Name == "OnRenderedMenu").Body.Instructions;
                int Hooks() => body.Count(i => i.Operand is MethodReference
                    { DeclaringType.FullName: "StardewModdingAPI.Framework.ModLoading.HostedModTab" });
                var draw = suite.GetType("UIInfoSuite2.Options.ModOptionsPageHandler").Methods
                    .Single(m => m.Name == "DrawButton").Body.Instructions;
                var firstUse = draw[4];
                HostedHarmonyCompatibility.Prepare(suite,"Annosz.UiInfoSuite2","2.3.8");
                check(draw[4] == firstUse, "unverified version keeps its own button drawing");
                check(Hooks()==0,"suite version guard");
                HostedHarmonyCompatibility.Prepare(suite,"Annosz.UiInfoSuite2","2.3.7");
                check(Hooks()==1,"one shared label hook");
                check(draw[4].OpCode == OpCodes.Ldloc_0 && draw[5].OpCode == OpCodes.Brtrue_S &&
                    draw[5].Operand == firstUse && draw[6].OpCode == OpCodes.Ret && draw[7] == firstUse,
                    "defer missing suite button, keep original drawing for initialized tab");
                var guard=body.Last(i=>i.Offset<body.Single(c=>c.Operand is MethodReference
                    { Name:"OptionsTabTooltip" }).Offset && i.OpCode.FlowControl==FlowControl.Cond_Branch);
                check(guard.OpCode==OpCodes.Brfalse && guard.Operand is Instruction destination && destination.Offset>guard.Offset+127,
                    "hover skip still branches forward past the tooltip");
            }
        }
        finally { AppContext.SetData("StarDuo.ModTabLabel",null); }

        using var npcAssembly = AssemblyDefinition.CreateAssembly(new("NPCMapLocations", new Version(3, 5, 2, 0)),
            "NPCMapLocations.dll", ModuleKind.Dll);
        var npc = npcAssembly.MainModule;
        npc.Mvid = new Guid("2ebc189a-c32d-4662-b645-373390cd9ff8");
        var npcHost = new TypeDefinition("NPCMapLocations", "ModEntry", TypeAttributes.Public, npc.TypeSystem.Object);
        npc.Types.Add(npcHost);
        var position = new TypeDefinition("NPCMapLocations.Framework", "WorldMapPosition", TypeAttributes.Public, npc.TypeSystem.Object);
        npc.Types.Add(position);
        var npcLookup = new MethodDefinition("GetWorldMapPosition", MethodAttributes.Public, position);
        npcHost.Methods.Add(npcLookup);
        foreach (var type in new[] { npc.TypeSystem.String, npc.TypeSystem.Int32, npc.TypeSystem.Int32, npc.ImportReference(typeof(HashSet<string>)) })
            npcLookup.Parameters.Add(new ParameterDefinition(type));
        npcLookup.Body.GetILProcessor().Emit(OpCodes.Ldnull);
        npcLookup.Body.GetILProcessor().Emit(OpCodes.Ret);
        Verify(npc, "Bouhm.NPCMapLocations", "3.5.2", npcLookup);

        using var mmap = AssemblyDefinition.CreateAssembly(new("MiscMapActionsProperties", new Version(1, 15, 2, 0)),
            "MiscMapActionsProperties.dll", ModuleKind.Dll);
        var map = mmap.MainModule;
        map.AssemblyReferences.Add(new AssemblyNameReference("0Harmony", new Version(2, 4, 3, 0)));
        var owner = new TypeDefinition("MiscMapActionsProperties.Framework.Location", "LightRays", TypeAttributes.Public, map.TypeSystem.Object);
        map.Types.Add(owner);
        var target = new MethodDefinition("IslandForestLocation_DrawRays_ReversePatch",
            MethodAttributes.Private | MethodAttributes.Static, map.TypeSystem.Void);
        owner.Methods.Add(target);
        target.Parameters.Add(new ParameterDefinition(new TypeReference("StardewValley", "GameLocation", map, map)));
        target.Parameters.Add(new ParameterDefinition(new TypeReference("Microsoft.Xna.Framework.Graphics", "SpriteBatch", map, map)));
        target.Body.GetILProcessor().Emit(OpCodes.Ret);
        map.Mvid = new Guid("1234a739-296b-4b6e-a73f-7b86e97d1094");
        Verify(map, "mushymato.MMAP", "1.15.1", target);
        map.Mvid = new Guid("afcb94a4-2ba0-4b40-ad69-6b74d67cdc85");
        Verify(map, "mushymato.MMAP", "1.15.2", target);

        var optimizer = new TypeDefinition("MiscMapActionsProperties.Framework.Wheels", "Optimization",
            TypeAttributes.Public, map.TypeSystem.Object);
        map.Types.Add(optimizer);
        var entryType = new TypeDefinition("MiscMapActionsProperties", "ModEntry", TypeAttributes.Public, map.TypeSystem.Object);
        map.Types.Add(entryType);
        var entry = new MethodDefinition("Entry", MethodAttributes.Public, map.TypeSystem.Void);
        entry.Parameters.Add(new ParameterDefinition(map.TypeSystem.Object));
        entryType.Methods.Add(entry);
        var setup = new MethodDefinition("Setup", MethodAttributes.Static, map.TypeSystem.Void);
        optimizer.Methods.Add(setup);
        var il = entry.Body.GetILProcessor();
        var end = il.Create(OpCodes.Ret);
        var opt = new FieldReference("Enable_doesTileHaveProperty_Optimization", map.TypeSystem.Boolean,
            new TypeReference("MiscMapActionsProperties", "ModConfig", map, map));
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, opt);
        il.Emit(OpCodes.Brfalse_S, end);
        var site = il.Create(OpCodes.Call, setup);
        il.Append(site);
        il.Append(end);
        bool Use(string id = "mushymato.MMAP", string version = "1.15.1")
            => HostedHarmonyCompatibility.UseOriginalTileLookup(map, id, version);
        check(!Use(), "different MMAP MVID untouched");
        map.Mvid = new Guid("1234a739-296b-4b6e-a73f-7b86e97d1094");
        check(!Use("other") && !Use(version: "1.15.2"), "owner and version must both match");
        opt.Name += "_changed";
        check(!Use() && site.OpCode == OpCodes.Call, "different switch untouched");
        opt.Name = "Enable_doesTileHaveProperty_Optimization";
        check(Use() && site.OpCode == OpCodes.Nop && site.Operand == null && site.Previous.Operand == end
            && !Use(), "skip just optional tile lookup once, preserve other code");

        void Verify(ModuleDefinition original, string id, string version, MethodDefinition expected)
        {
            using var stream = new MemoryStream();
            original.Write(stream);
            stream.Position = 0;
            using var input = ModuleDefinition.ReadModule(stream);
            int Prepare() => HostedHarmonyCompatibility.Prepare(input, id, version);
            check(HostedHarmonyCompatibility.Prepare(input, "other", version) == 0, id + " owner");
            check(HostedHarmonyCompatibility.Prepare(input, id, "1.0.0") == 0, id + " version");
            input.Mvid = Guid.Empty;
            check(Prepare() == 0, id + " unknown build");
            input.Mvid = original.Mvid;
            input.Attributes |= ModuleAttributes.StrongNameSigned;
            check(Prepare() == 0, id + " signed");
            input.Attributes &= ~ModuleAttributes.StrongNameSigned;
            var method = input.GetType(expected.DeclaringType.FullName).Methods.Single();
            method.Parameters.Add(new ParameterDefinition(input.TypeSystem.Boolean));
            check(Prepare() == 0, id + " wrong signature");
            method.Parameters.RemoveAt(method.Parameters.Count - 1);
            check(Prepare() == 1 && Prepare() == 0, id + " prepares once");
            check(method.CustomAttributes.Count(a => a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute") == 1,
                id + " managed entry point");
        }
    }

    internal static void Run(Action<bool, string> check, string home)
    {
        CheckKnownTargets(check);
        using var dll = AssemblyDefinition.CreateAssembly(new("LocalHooks", new Version(1, 0)), "LocalHooks.dll", ModuleKind.Dll);
        var module = dll.MainModule;
        var harmony = new AssemblyNameReference("0Harmony", new Version(2, 4, 3, 0));
        module.AssemblyReferences.Add(harmony);
        var owner = new TypeDefinition("Example", "Hooks", TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(owner);

        MethodDefinition Method(string name)
        {
            var m = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            m.Body.GetILProcessor().Emit(OpCodes.Ret);
            owner.Methods.Add(m);
            return m;
        }
        CustomAttribute Mark(string name, string? target = null)
        {
            var attribute = new TypeReference("HarmonyLib", name, module, harmony);
            var ctor = new MethodReference(".ctor", module.TypeSystem.Void, attribute) { HasThis = true };
            var mark = new CustomAttribute(ctor);
            if (target != null)
            {
                var type = module.ImportReference(typeof(Type));
                ctor.Parameters.Add(new ParameterDefinition(type));
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
                mark.ConstructorArguments.Add(new CustomAttributeArgument(type, owner));
                mark.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, target));
            }
            return mark;
        }
        Method("Calculate");
        owner.CustomAttributes.Add(Mark("HarmonyPatch", "Calculate"));
        Method("Original").CustomAttributes.Add(Mark("HarmonyReversePatch"));
        Method("Other");
        Method("Ambiguous");
        Method("Ambiguous").Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        owner.CustomAttributes.Add(Mark("HarmonyPatch", "Ambiguous"));
        var generic = Method("Generic");
        generic.GenericParameters.Add(new GenericParameter("T", generic));
        generic.CustomAttributes.Add(Mark("HarmonyReversePatch"));

        using var bytes = new MemoryStream();
        dll.Write(bytes);
        bytes.Position = 0;
        using var parsed = AssemblyDefinition.ReadAssembly(bytes);
        var input = parsed.MainModule;
        check(HostedHarmonyCompatibility.Prepare(input) == 2, "prepare exactly two explicit Harmony targets");
        check(HostedHarmonyCompatibility.Prepare(input) == 0, "ignore previously prepared targets");
        var marked = input.GetType(owner.FullName).Methods.Where(m =>
            m.CustomAttributes.Any(a => a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute"));
        check(marked.Select(m => m.Name).Order().SequenceEqual(["Calculate", "Original"]), "skip overloads and generics");

        // Round-trip a real method lookup and an identically shaped lookup
        // used to construct a patch callback. Only the former needs dispatch.
        using (var typed = new MemoryStream())
        {
            var mark = Mark("HarmonyPatch", "Ambiguous");
            var types = new ArrayType(module.ImportReference(typeof(Type)));
            mark.Constructor.Parameters.Add(new ParameterDefinition(types));
            mark.ConstructorArguments.Add(new CustomAttributeArgument(types,
                new[] { new CustomAttributeArgument(types.ElementType, module.TypeSystem.Int32) }));
            owner.CustomAttributes.Add(mark);
            Method("Selected");
            Method("ByName");Method("ByType");Method("NotLocal");
            Method("NoSignature");
            Method("NoSignature").Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            Method("Handler");
            Method("FromSplit");
            var split = new TypeDefinition("Example", "Split", TypeAttributes.Public, module.TypeSystem.Object);
            module.Types.Add(split);
            var declare = Mark("HarmonyPatch", "FromSplit");
            declare.Constructor.Parameters.RemoveAt(1);
            declare.ConstructorArguments.RemoveAt(1);
            split.CustomAttributes.Add(declare);
            var choose = Mark("HarmonyPatch", "FromSplit");
            choose.Constructor.Parameters.RemoveAt(0);
            choose.ConstructorArguments.RemoveAt(0);
            split.CustomAttributes.Add(choose);
            void SeparateSignature(string name, bool conflict)
            {
                Method(name).Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
                Method(name).Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
                var group = new TypeDefinition("Example", name + "Patch", TypeAttributes.Public, module.TypeSystem.Object);
                module.Types.Add(group);
                var target = Mark("HarmonyPatch", name);
                var args = Mark("HarmonyPatch");
                args.Constructor.Parameters.Add(new ParameterDefinition(types));
                args.ConstructorArguments.Add(new CustomAttributeArgument(types,
                    new[] { new CustomAttributeArgument(types.ElementType, module.TypeSystem.String) }));
                group.CustomAttributes.Add(args);
                group.CustomAttributes.Add(target);
                if (conflict) group.CustomAttributes.Add(args);
            }
            SeparateSignature("SplitOverload", false);
            SeparateSignature("Conflict", true);
            var provider = Method("TargetMethod");
            provider.CustomAttributes.Add(Mark("HarmonyTargetMethod"));
            var generator = provider.Body.GetILProcessor();
            provider.Body.Instructions.Clear();
            void Lookup(ILProcessor body, string name)
            {
                body.Emit(OpCodes.Ldtoken, owner);
                body.Emit(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!));
                body.Emit(OpCodes.Ldstr, name);
                body.Emit(OpCodes.Callvirt, module.ImportReference(typeof(Type).GetMethod(nameof(Type.GetMethod), [typeof(string)])!));
            }
            Lookup(generator, "Selected");
            provider.ReturnType = module.ImportReference(typeof(System.Reflection.MethodInfo));
            generator.Emit(OpCodes.Ret);
            var install = Method("Install");
            var installer = install.Body.GetILProcessor();
            install.Body.Instructions.Clear();
            var patchType = new TypeReference("HarmonyLib", "HarmonyMethod", module, harmony);
            var constructor = new MethodReference(".ctor", module.TypeSystem.Void, patchType) { HasThis = true };
            constructor.Parameters.Add(new ParameterDefinition(provider.ReturnType));
            var patch = new MethodReference("Patch", module.TypeSystem.Void,
                new TypeReference("HarmonyLib", "Harmony", module, harmony));
            patch.Parameters.Add(new ParameterDefinition(patchType));
            Lookup(installer, "Handler");
            installer.Emit(OpCodes.Newobj, constructor);
            installer.Emit(OpCodes.Call, patch);
            installer.Emit(OpCodes.Ret);
            dll.Write(typed);
            typed.Position = 0;
            using var image = AssemblyDefinition.ReadAssembly(typed);
            var source = image.MainModule;
            source.Attributes |= ModuleAttributes.StrongNameSigned;
            check(HostedHarmonyCompatibility.Prepare(source) == 0, "signed modules are untouched");
            source.Attributes &= ~ModuleAttributes.StrongNameSigned;
            check(HostedHarmonyCompatibility.Prepare(source) == 6, "overload and selector entries");
            var selected = source.GetType(owner.FullName).Methods.Where(m =>
                m.CustomAttributes.Any(a => a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute")).ToArray();
            check(selected.Single(m => m.Name == "Ambiguous").Parameters.Count == 1, "explicit parameter list");
            check(selected.Single(m => m.Name == "SplitOverload").Parameters[0].ParameterType.MetadataType == MetadataType.String,
                "overload signature from separate annotation");
            check(!selected.Any(m => m.Name == "Conflict"), "no ambiguous split signatures");
            check(selected.Any(m => m.Name == "FromSplit"), "separate type and method attributes");
            check(selected.Any(m => m.Name == "Selected") && selected.All(m => m.Name != "Handler"), "ignore callbacks");
            check(HostedHarmonyCompatibility.Prepare(source) == 0, "repeat dynamic pass");
            var targetType = source.GetType(owner.FullName);
            var accessTools = new TypeReference("HarmonyLib", "AccessTools", source, source.AssemblyReferences.Single(a => a.Name == "0Harmony"));
            var selector = targetType.Methods.Single(m => m.Name == "TargetMethod");
            selector.Body.Instructions.Clear();
            var calls = selector.Body.GetILProcessor();
            MethodReference Access(string name, Type result, params Type[] args)
            {
                var call = new MethodReference(name, source.ImportReference(result), accessTools);
                foreach (var arg in args) call.Parameters.Add(new ParameterDefinition(source.ImportReference(arg)));
                return call;
            }
            foreach (string request in new[] { "Example.Hooks:ByName", "Example.Hooks:NoSignature",
                         "Elsewhere.Hooks:NotLocal", "Hooks:NotLocal", "Example.Hooks:No:Signature" })
            {
                calls.Emit(OpCodes.Ldstr, request);
                calls.Emit(OpCodes.Ldnull);calls.Emit(OpCodes.Ldnull);
                calls.Emit(OpCodes.Call, Access("Method", typeof(System.Reflection.MethodInfo), typeof(string), typeof(Type[]), typeof(Type[])));
                calls.Emit(OpCodes.Pop);
            }
            calls.Emit(OpCodes.Ldstr, "Example.Hooks");
            calls.Emit(OpCodes.Call, Access("TypeByName",typeof(Type),typeof(string)));
            calls.Emit(OpCodes.Ldstr, "ByType");
            calls.Emit(OpCodes.Callvirt, source.ImportReference(typeof(Type).GetMethod(nameof(Type.GetMethod), [typeof(string)])!));
            calls.Emit(OpCodes.Ret);
            check(HostedHarmonyCompatibility.Prepare(source) == 2, "two literal AccessTools forms");
            var named = targetType.Methods.Where(m => m.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute")).Select(m => m.Name).ToArray();
            check(named.Contains("ByName") && named.Contains("ByType") && !named.Contains("NotLocal") &&
                !named.Contains("NoSignature"), "exact local targets, no foreign or ambiguous matches");
            check(HostedHarmonyCompatibility.Prepare(source) == 0, "named preparation is idempotent");
        }

        var winforms = new AssemblyNameReference("System.Windows.Forms", new Version(4, 0))
            { PublicKeyToken = Convert.FromHexString("B77A5C561934E089") };
        module.AssemblyReferences.Add(winforms);
        bool Clipboard(string name, Type type, params Type[] parameters)
        {
            var method = new MethodReference(name, module.ImportReference(type),
                new TypeReference("System.Windows.Forms", "Clipboard", module, winforms));
            foreach (Type p in parameters) method.Parameters.Add(new ParameterDefinition(module.ImportReference(p)));
            var instruction = Instruction.Create(OpCodes.Call, method);
            var paths = HostedModPaths.Create(module, true)!;
            bool changed = paths.BeforeValidation(instruction);
            paths.Inspect(instruction);
            if (changed) check(paths.DesktopCalls == 1 && paths.Finish(false)
                && ((MethodReference)instruction.Operand).DeclaringType.Name == nameof(HostedDesktopApi),
                "WinForms calls remap before validation, exactly once");
            return changed;
        }
        check(Clipboard("SetText", typeof(void), typeof(string)) && Clipboard("GetText", typeof(string))
            && Clipboard("ContainsText", typeof(bool)), "exact text API signatures");
        check(!Clipboard("GetText", typeof(string), typeof(int)) && !Clipboard("Clear", typeof(void))
            && !Clipboard("GetText", typeof(object)), "unsupported clipboard operations are untouched");
        bool WithFormat(string name, int format, bool fake = false)
        {
            var fn = new MethodReference(name, name == "GetText" ? module.TypeSystem.String :
                name == "ContainsText" ? module.TypeSystem.Boolean : module.TypeSystem.Void,
                new TypeReference("System.Windows.Forms", "Clipboard", module, winforms));
            if (name == "SetText") fn.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            fn.Parameters.Add(new ParameterDefinition(new TypeReference("System.Windows.Forms", "TextDataFormat",
                module, fake ? harmony : winforms, true)));
            var body = Method("Format" + owner.Methods.Count).Body.GetILProcessor();
            body.Emit(format switch { 0 => OpCodes.Ldc_I4_0, 1 => OpCodes.Ldc_I4_1, _ => OpCodes.Ldc_I4_2 });
            var call = body.Create(OpCodes.Call, fn);
            body.Append(call);
            return HostedModPaths.Create(module, true)!.BeforeValidation(call);
        }
        check(WithFormat("GetText", 0) && WithFormat("SetText", 1) && WithFormat("ContainsText", 1),
            "plain text format overloads");
        check(!WithFormat("GetText", 2) && !WithFormat("GetText", 0, true), "ignore rich text and lookalikes");
        winforms.PublicKeyToken = new byte[8];
        check(!Clipboard("GetText", typeof(string)), "skip same-name non-framework assembly");

        var start = module.ImportReference(typeof(Process).GetMethod(nameof(Process.Start), [typeof(ProcessStartInfo)])!);
        var il = Method("Open").Body.GetILProcessor();
        var call = il.Create(OpCodes.Call, start);
        il.Append(call);
        il.Emit(OpCodes.Ret);
        check(!HostedDesktopApi.Rewrite(module, call, start), "process handle is consumed");
        il.InsertAfter(call, il.Create(OpCodes.Pop));
        check(HostedDesktopApi.Rewrite(module, call, start), "discarded process handle");
        string? requested = null;
        AppContext.SetData("StarDuo.ModDocuments", home);
        AppContext.SetData("StarDuo.RequestModLink", (Action<string>)(value => requested = value));
        try
        {
            string? text = null;
            AppContext.SetData("StarDuo.ReadText", (Func<string>)(() => text ?? string.Empty));
            AppContext.SetData("StarDuo.WriteText", (Action<string>)(v => text = v));
            AppContext.SetData("StarDuo.HasText", (Func<bool>)(() => text != null));
            check(!HostedDesktopApi.HasText(), "no text");
            HostedDesktopApi.WriteText("控件 中文 🐟");
            check(HostedDesktopApi.HasText() && HostedDesktopApi.ReadText() == "控件 中文 🐟", "unicode text");
            HostedDesktopApi.WritePlain("春 26", 1);
            check(HostedDesktopApi.HasPlain(0) && HostedDesktopApi.ReadPlain(1) == "春 26", "Unicode clipboard round trip");
            try { HostedDesktopApi.WritePlain("not allowed", 2); check(false, "unexpected rich text"); }
            catch (PlatformNotSupportedException) { check(text == "春 26", "unsupported format preserves text"); }
            check(HostedDesktopApi.GameEntry() == Path.Combine(home, "Game", "Stardew Valley.dll"), "game path");
            var pictures = HostedDesktopApi.FolderWithOption(Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolderOption.DoNotVerify);
            check(!Directory.Exists(pictures), "path lookup has no side effects");
            check(HostedDesktopApi.FolderWithOption(Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolderOption.Create) == pictures && Directory.Exists(pictures), "create exports");
            check(HostedDesktopApi.Folder(Environment.SpecialFolder.MyDocuments) == home, "profile documents");
            string export = HostedDesktopApi.Folder(Environment.SpecialFolder.Desktop);
            check(Directory.Exists(export) && Path.GetDirectoryName(export) == home
                && export == HostedDesktopApi.Folder(Environment.SpecialFolder.DesktopDirectory), "desktop export directory");
            HostedDesktopApi.OpenLink(new ProcessStartInfo("https://example.invalid/guide") { UseShellExecute = true });
            check(requested == "https://example.invalid/guide", "request confirmation only");
            foreach (string url in new[] { "file:///tmp/item", "x-app:test", "https://user@host.test/", "http://localhost/", "cmd.exe" })
            {
                requested = null;
                try { HostedDesktopApi.OpenAddress(url); }
                catch (PlatformNotSupportedException) { }
                check(requested == null, "blocked scheme, command, userinfo or localhost");
            }
            try { HostedDesktopApi.OpenLink(new ProcessStartInfo("https://example.invalid/", "arg") { UseShellExecute = true }); }
            catch (PlatformNotSupportedException) { }
            check(requested == null, "no command arguments");
        }
        finally
        {
            AppContext.SetData("StarDuo.ReadText", null);
            AppContext.SetData("StarDuo.WriteText", null);
            AppContext.SetData("StarDuo.HasText", null);
            AppContext.SetData("StarDuo.RequestModLink", null);
            AppContext.SetData("StarDuo.ModDocuments", null);
        }
    }
}
