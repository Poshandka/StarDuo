using StardewModdingAPI.Framework.ModLoading;

internal static class SpritePairChecks
{
    internal static void Run(Action<bool,string> check)
    {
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
