using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;

internal static class AssemblyReferenceChecks
{
    private sealed class Resolver : IAssemblyResolver
    {
        internal AssemblyDefinition? Current;
        public AssemblyDefinition Resolve(AssemblyNameReference name) =>
            name.FullName == Current?.Name.FullName ? Current : throw new AssemblyResolutionException(name);
        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);
        public void Dispose() => Current = null;
    }

    private static (byte[] Dll, byte[] Symbols) Emit(AssemblyDefinition assembly)
    {
        using var dll = new MemoryStream();
        using var symbols = new MemoryStream();
        assembly.Write(dll, new WriterParameters
        {
            WriteSymbols = true, SymbolStream = symbols, SymbolWriterProvider = new PortablePdbWriterProvider()
        });
        return (dll.ToArray(), symbols.ToArray());
    }

    private static (byte[] Dll, byte[] Symbols) MakeImage()
    {
        using var a = AssemblyDefinition.CreateAssembly(new("ReferenceTest", new Version(1, 2, 3, 4)),
            "ReferenceTest.dll", ModuleKind.Dll);
        var module = a.MainModule;
        module.Resources.Add(new EmbeddedResource("data", ManifestResourceAttributes.Private, new byte[20000]));
        var t = new TypeDefinition("Sample", "Api", TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(t);
        var m = new MethodDefinition("Value", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Int32);
        t.Methods.Add(m);
        var il = m.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4, 17);
        il.Emit(OpCodes.Ret);
        m.DebugInformation.SequencePoints.Add(new SequencePoint(m.Body.Instructions[0], new Document("sample.cs"))
        {
            StartLine = 42, StartColumn = 1, EndLine = 42, EndColumn = 20
        });
        return Emit(a);
    }

    private static AssemblyDefinition Read((byte[] Dll, byte[] Symbols) image, Resolver resolver) =>
        AssemblyDefinition.ReadAssembly(new MemoryStream(image.Dll, false), new ReaderParameters(ReadingMode.Immediate)
        {
            AssemblyResolver = resolver, ReadSymbols = true, SymbolStream = new MemoryStream(image.Symbols, false),
            SymbolReaderProvider = new PortablePdbReaderProvider()
        });

    internal static void Run(Action<bool, string> check)
    {
        var input = MakeImage();
        foreach (bool rewrite in new[] { false, true })
        {
            using var resolver = new Resolver();
            var source = Read(input, resolver);
            var module = source.MainModule;
            var m = module.GetType("Sample.Api").Methods.Single();
            if (rewrite) m.Body.Instructions[0].Operand = 29;
            var runtime = rewrite ? Emit(source) : input;
            var expected = rewrite ? 29 : 17;
            var owned = new HashSet<IDisposable> { source };
            var other = MakeImage();
            using var foreign = new Resolver();
            AssemblyDefinition Reference(byte[] bytes) => HostedAssemblyReference.ForResolver(source, bytes, resolver, owned);
            check(Reference(other.Dll) == source, "same name, different MVID");
            check(Reference(new byte[20000]) == source && Reference(new byte[200]) == source, "bad or small image");
            check(HostedAssemblyReference.ForResolver(source, runtime.Dll, foreign, owned) == source, "other resolver");
            check(HostedAssemblyReference.ForResolver(source, runtime.Dll, resolver, new()) == source, "not loader owned");
            check(owned.SetEquals([source]) && source.MainModule.HasSymbols, "fallback keeps ownership and symbols");

            using var compact = Reference(runtime.Dll);
            check(compact != source && owned.SetEquals([compact]), "release original after handoff");
            resolver.Current = compact;
            using var consumer = ModuleDefinition.CreateModule("Consumer", new ModuleParameters { AssemblyResolver = resolver });
            var type = new TypeReference("Sample", "Api", consumer, AssemblyNameReference.Parse(compact.Name.FullName));
            var linked = new MethodReference("Value", consumer.TypeSystem.Int32, type).Resolve();
            check(linked != null && (int)linked.Body.Instructions[0].Operand == expected, "other mod sees exact IL");
            var data = (EmbeddedResource)compact.MainModule.Resources.Single();
            check(data.GetResourceData().Length == 20000, "lazy data survives original disposal");
            using var debug = Read(runtime, resolver);
            check(debug.MainModule.GetType("Sample.Api").Methods.Single().DebugInformation.SequencePoints.Single().StartLine == 42,
                "runtime PDB remains readable");
        }
    }
}
