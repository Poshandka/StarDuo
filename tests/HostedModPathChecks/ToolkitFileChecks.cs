using Mono.Cecil;
using StardewModdingAPI.Framework.ModLoading;

internal static class ToolkitFileChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory();
        var previous = AppContext.GetData("StarDuo.ToolkitSidecars");
        try
        {
            void Add(string name) => File.WriteAllText(Path.Combine(root.FullName, name), "");
            Add("物品.png");
            Add("a.pytk.json.bak");
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("sub").FullName, "a.pytk"), "");
            check(ToolkitTextureFiles.ForImage(root).Length == 2, "unbound host");
            AppContext.SetData("StarDuo.ToolkitSidecars", (Func<DirectoryInfo, bool>)ToolkitImageScan.HasSidecars);
            check(ToolkitTextureFiles.ForImage(root).Length == 0, "image folder without metadata");
            foreach (var suffix in new[] { ".pytk", ".pytk.json" })
            {
                Add(".隐藏" + suffix);
                check(ToolkitTextureFiles.ForImage(root).Select(x => x.Name)
                    .SequenceEqual(root.GetFiles().Select(x => x.Name)), "full original list with sidecar");
                File.Delete(Path.Combine(root.FullName, ".隐藏" + suffix));
                check(ToolkitTextureFiles.ForImage(root).Length == 0, "no cached sidecar result");
            }
        }
        finally
        {
            AppContext.SetData("StarDuo.ToolkitSidecars", previous);
            root.Delete(true);
        }

        if (Environment.GetEnvironmentVariable("STARDUO_TEST_PYTK_DLL") is not { Length: > 0 } input) return;
        const string id = "Platonymous.Toolkit";
        var bytes = File.ReadAllBytes(input);
        using var mod = ModuleDefinition.ReadModule(new MemoryStream(bytes));
        SpriteDrawCompatibility.RecordInput(mod, bytes);
        check(SpriteDrawCompatibility.TryApply(id, mod), "verified toolkit");
        var body = mod.GetType("PyTKLite.PyTKLiteMod").Methods.Single(m => m.Name == "LoadRawImageData").Body;
        var expected = Environment.GetEnvironmentVariable("STARDUO_TEXTURE_SCAN") == "313" ? 0 : 1;
        check(body.Instructions.Count(i => i.Operand is MethodReference { Name: "ForImage" }) == expected &&
            body.Instructions.Count(i => i.Operand is MethodReference { Name: "GetFiles" }) == 1 - expected,
            "toolkit directory call only");
        using var repack = ModuleDefinition.ReadModule(new MemoryStream(bytes));
        SpriteDrawCompatibility.RecordInput(repack, [.. bytes, 0]);
        check(!SpriteDrawCompatibility.TryApply(id, repack), "unknown toolkit bytes unchanged");
    }
}
