using SteamLab;
using StarDuo.ModManagement;
try {
    if (args.Length==5 && args[0]=="repair"){
        var mode=Enum.Parse<LocalRepair.Mode>(args[4]);
        using var stop=new CancellationTokenSource();
        void Status(string text)
        {
            if(Environment.GetEnvironmentVariable("LAB_CANCEL_STEP")==text) stop.Cancel();
        }
        var result=LocalRepair.Run(Path.GetFullPath(args[1]),Path.GetFullPath(args[2]),
            Path.GetFullPath(args[3]),mode,Status,stop.Token);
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
