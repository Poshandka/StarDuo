using SteamLab;
using StarDuo.ModManagement;
try {
    if (args.Length==3 && args[0]=="tile-reader")
    {
        var source = Path.Combine(args[1], "xTile.dll");
        var hash = Verifier.Hash(source);
        var file = Verifier.MapReader(args[1], args[2], hash);
        if (file == source || Verifier.Hash(source) != hash ||
            file != Verifier.MapReader(args[1], args[2], hash)) return 43;
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(file);
        var type = module.GetType("xTile.ObjectModel.Component");
        if (!type.Interfaces.Any(i => i.InterfaceType.FullName == typeof(StarDuo.ModRuntime.IPlainTile).FullName) ||
            !type.Methods.Any(m => m.Name=="__StarDuo_Unopened" && m.IsPublic) ||
            !type.Methods.Any(m => m.Name=="__StarDuo_CopyUnopened" && m.IsPublic) ||
            !type.Methods.Any(m => m.Name=="PrepareZeroTransforms" && m.IsVirtual && m.IsFinal)) return 44;
        var changed=File.ReadAllBytes(source);
        changed[^1] ^= 1;
        if (TmxIdentity.DeviceImage(changed) != null) return 45;
        try { Verifier.MapReader(args[1], args[2], "mismatch"); return 46; }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS optional map clone, original, reuse, mismatch, unknown image");
        return 0;
    }
    if (args.Length==5 && args[0]=="repair"){
        var mode=Enum.Parse<LocalRepair.Mode>(args[4]);
        using var stop=new CancellationTokenSource();
        void Status(string text)
        {
            if(Environment.GetEnvironmentVariable("LAB_CANCEL_STEP")==text) stop.Cancel();
        }
        var result=LocalRepair.Run(Path.GetFullPath(args[1]),Path.GetFullPath(args[2]),
            Path.GetFullPath(args[3]),mode,Status,stop.Token);
        if (result.MissingOriginals > 0 && mode == LocalRepair.Mode.Rebuild)
        {
            var store = Path.GetFullPath(args[1]);
            var slot = Path.Combine(store, File.ReadAllText(Path.Combine(store, "current")));
            var previous = System.Text.Json.JsonSerializer.Deserialize<Verifier.Receipt>(
                File.ReadAllBytes(Path.Combine(slot, "verified.json")))!;
            var old = previous with { FrameworkSha256 = Verifier.Hash(args[3]) };
            foreach (int rev in new[] { 0, 1, 2, 3, 4, 5, 6, 47 })
                if (LocalRepair.CanDeferUpgrade(old with { Adapter = rev }, args[3], result) != (rev < Verifier.AdapterRevision))
                    return 41;
            if (LocalRepair.CanDeferUpgrade(old with { Adapter = 1, FrameworkSha256 = "different" }, args[3], result)
                || LocalRepair.CanDeferUpgrade(old with { Adapter = 1 }, args[3], result with { MissingContent = 1 }))
                return 42;
        }
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
        return 0;
    }
    if (args.Length==3 && args[0]=="check-index"){
        var store=Path.GetFullPath(args[1]);
        var key=File.ReadAllText(Path.Combine(store,"current"));
        if (!Guid.TryParseExact(key,"N",out _)) return 31;
        var version=Path.Combine(store,key);
        string target=Path.Combine(Path.GetFullPath(args[2]),"lab-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        foreach(var file in new[]{"Mods","Saves"}){
            var dest=Directory.CreateDirectory(Path.Combine(target,"Game",file));
            File.WriteAllText(Path.Combine(dest.FullName,"fixture.txt"),"private-test");
        }
        BundledRuntimeInstaller.Result Install()=>BundledRuntimeInstaller.Install(Path.Combine(version,"GameRuntime"),
            Path.Combine(version,"GameRuntimeManifest.json"),Path.Combine(target,"Game"),Path.Combine(target,"run","receipt.json"));
        var first=Install();var second=Install();
        if(first.Files!=3572 ||first.CopiedFiles!=3572 || second.CopiedFiles!=0 ||second.ReusedFiles!=3572) return 32;
        foreach(var file in new[]{"Mods","Saves"})if(File.ReadAllText(Path.Combine(target,"Game",file,"fixture.txt"))!="private-test")return 33;
        Console.WriteLine($"Index verified in scratch sandbox. Copies {first.CopiedFiles}, reused {second.ReusedFiles}, sentinel Mod and save untouched.");
        Directory.Delete(target,true);
        return 0;
    }
    var receipt=Verifier.Prepare(args[0],args[1],args[2],false,Console.WriteLine,CancellationToken.None);
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(receipt));
} catch (Exception e) { Console.Error.WriteLine(e); return 1; }
return 0;
