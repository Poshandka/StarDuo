using StardewModdingAPI.Framework.ModLoading;

internal static class SpritePairChecks
{
    internal static void Run(Action<bool,string> check)
    {
        static (string,int) Describe(object patch) => patch switch
        {
            "sink" => ("sunflower", 3), "stove" => ("yellog", 3), "island" => ("sunflower", 16),
            "fridge" => ("furniture", 2), _ => default
        };
        List<List<string>> edits = [["sink","beams","island"],["unknown"],["stove"],["fridge"]];
        var original = edits[0];
        check(HostedKitchenOrder.Style("Yri.YK","1.0.1") == "yellog" &&
            HostedKitchenOrder.Style("Yri.YK","1.0.2") == null &&
            HostedKitchenOrder.Slot(16,192,80,48) == 3 && HostedKitchenOrder.Slot(16,180,80,48) == 0,
            "kitchen identity and rectangle bounds");
        foreach (var mode in new[]{"auto","missing","industrial"})
            check(HostedKitchenOrder.Select(edits,mode,Describe)==null && ReferenceEquals(original,edits[0]),
                "missing style must keep original sequence");
        var winner=HostedKitchenOrder.Select(edits,"sunflower",Describe);
        check(ReferenceEquals(winner,edits[^1]) && edits.SelectMany(q=>q).SequenceEqual(
            new[]{"beams","island","unknown","stove","fridge","sink"}) && original.Count==3,
            "keep independent edits in place and preserve CP source lists");
        List<List<string>> single = [["fridge"],["beams"]];
        check(HostedKitchenOrder.Select(single,"furniture",Describe)==null && single.Count==2,
            "no active overlap");
        List<List<string>> split = [["fridge"],["sink"],["fridge","beams"]];
        check(HostedKitchenOrder.Select(split,"furniture",Describe) is List<string> {Count:2}
            && split.Count==3 && split.All(g=>g.Count>0),"no duplicate actions or empty CP groups");
        const string a = "CP.Peachyogurt.Sprites", b = "Ppori.AllNPCSprites";
        var targets = new[]{"Abigail","Alex","Elliott","Emily","Haley","Harvey",
            "Leah","Maru","Penny","Sam","Sebastian","Shane"}.SelectMany(
                id => new[]{"", "_Beach", "_Winter"}.Select(end => "Characters/" + id + end))
            .Concat(new[]{"Characters/Maru_Hospital","Characters/Shane_JojaMart","Characters/Sam_JojaMart",
                "LooseSprites/cowPhotos","LooseSprites/cowPhotosWinter"});
        foreach (var asset in targets)
        {
            check(HostedSpritePair.Choose(asset,a,"1.1.0",b,"1.0.0",2)==-1 &&
                  HostedSpritePair.Choose(asset.ToUpperInvariant().Replace('/', '\\'),b,"1.0.0",a,"1.1.0",2)==1,
                "same focused sprite in either order");
        }
        foreach (var key in new[]{"Portraits/Maru","Characters/Maru_Hospital_Winter",
                 "Characters/Maru/Other","Characters/Rasmodius","Characters/Maru_Extra","Maps/FarmHouse"})
            check(HostedSpritePair.Choose(key,a,"1.1.0",b,"1.0.0",2)==0,"unrelated asset");
        const string hospital = "Characters/Maru_Hospital";
        check(HostedSpritePair.Choose(hospital,a,"1.2.0",b,"1.0.0",2)==0 &&
              HostedSpritePair.Choose(hospital,a,"1.1.0",b,"1.0.1",2)==0 &&
              HostedSpritePair.Choose(hospital,a,"1.1.0",b,"1.0.0",3)==0 &&
              HostedSpritePair.Choose(hospital,a,"1.1.0",b+"2","1.0.0",2)==0,
              "unknown loader or patch count");
    }
}
