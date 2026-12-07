#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buffs;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;

/// <summary>Optional single-player helpers using the original game transactions.</summary>
internal sealed class FarmHelpers
{
    private const string SpeedId="StarDuo.Helpers.Speed";
    private static FarmHelpers? instance;
    private readonly Queue<Action> jobs=[];
    private Farmer? farmer;
    private ulong farm;
    private GameLocation? jobLocation;
    private bool energy,freeze,speed;
    private int done,total,result;
    public FarmHelpers()=>instance=this;
    private bool Current=>farmer==Game1.player&&farm==Game1.uniqueIDForThisGame;
    private static bool Allowed=>MobileWorld.Ready&&!Game1.IsMultiplayer&&!Game1.eventUp&&
        Game1.currentMinigame==null&&!Game1.showingEndOfNightStuff&&!MobileCheckpoint.Saving;
    public static bool ClockPrefix()=>instance==null||!Allowed||!instance.Current||!instance.freeze;
    public object Diagnostic=>new {energy,freeze,speed,done,total,result,busy=jobs.Count>0};
    public void Update()
    {
        if(!Allowed||!Current)
        {
            Reset();
            if(Allowed){farmer=Game1.player;farm=Game1.uniqueIDForThisGame;farmer.buffs.Remove(SpeedId);}
            return;
        }
        if(energy)farmer!.Stamina=farmer.MaxStamina;
        if(speed&&!farmer!.buffs.IsApplied(SpeedId))ApplySpeed();
        if(jobs.Count==0)return;
        if(Game1.currentLocation!=jobLocation){jobs.Clear();result=-1;return;}
        // Bound large farms to a few original game calls per update.
        for(int i=0;i<16&&jobs.TryDequeue(out var job);i++)
        {
            try{job();done++;}
            catch{jobs.Clear();result=-1;throw;}
        }
        if(jobs.Count==0)result=1;
    }
    public void Reset()
    {
        farmer?.buffs.Remove(SpeedId);farmer=null;farm=0;
        energy=freeze=speed=false;jobs.Clear();jobLocation=null;done=total=result=0;
    }
    private void ApplySpeed()
    {
        var effects=new BuffEffects();effects.Speed.Value=3;
        farmer!.buffs.Apply(new Buff(SpeedId,source:"Stardew",duration:Buff.ENDLESS,
            effects:effects,displayName:"快速行走",description:"农场辅助：移动速度 +3"));
    }
    private void Start(IEnumerable<Action> work)
    {
        jobLocation=Game1.currentLocation;done=0;result=0;
        foreach(var job in work)jobs.Enqueue(job);
        total=jobs.Count;if(total==0)result=2;
    }
    private static IEnumerable<HoeDirt> Soil()
    {
        foreach(var feature in Game1.currentLocation.terrainFeatures.Values)
            if(feature is HoeDirt dirt)yield return dirt;
        foreach(var obj in Game1.currentLocation.Objects.Values)
            if(obj is IndoorPot pot)yield return pot.hoeDirt.Value;
    }
    public bool Handle(string name,long argument)
    {
        if(!name.StartsWith("helper_"))return false;
        if(!Allowed||Game1.activeClickableMenu!=null||jobs.Count>0){result=-1;return true;}
        if(!Current)Update();
        var player=Game1.player;
        result=1;done=total=0;
        switch(name)
        {
            case "helper_energy":energy=argument!=0;break;
            case "helper_freeze":freeze=argument!=0;break;
            case "helper_speed":
                speed=argument!=0;if(speed)ApplySpeed();else player.buffs.Remove(SpeedId);break;
            case "helper_heal":player.health=player.maxHealth;player.Stamina=player.MaxStamina;break;
            case "helper_money":player.Money=(int)Math.Min(999999999L,(long)player.Money+10000);break;
            case "helper_water":
                Start(Soil().Where(dirt=>!dirt.isWatered()&&dirt.needsWatering())
                    .Distinct().Select(dirt=>(Action)(()=>dirt.state.Value=HoeDirt.watered)).ToArray());break;
            case "helper_grow":
                Start(Soil().Select(dirt=>dirt.crop).Where(crop=>crop!=null&&!crop.dead.Value)
                    .Distinct().Select(crop=>(Action)(()=>crop!.growCompletely())).ToArray());break;
            case "helper_skills":
                Start(Enumerable.Range(0,5).Where(skill=>player.GetUnmodifiedSkillLevel(skill)<10)
                    .Select(skill=>(Action)(()=>
                    {
                        int level=player.GetUnmodifiedSkillLevel(skill);
                        int needed=Farmer.getBaseExperienceForLevel(level+1)-player.experiencePoints[skill];
                        if(needed>0)player.gainExperience(skill,needed);
                    })).ToArray());break;
            case "helper_friends":
                var work=new List<Action>();
                Utility.ForEachVillager(npc=>
                {
                    work.Add(()=>
                    {
                        if(!player.friendshipData.TryGetValue(npc.Name,out var friendship))
                            player.friendshipData[npc.Name]=friendship=new Friendship();
                        int before=friendship.Points;
                        if(before<2500)player.changeFriendship(2500-before,npc);
                        friendship.Points=Math.Max(2500,Math.Max(before,friendship.Points));
                    });return true;
                });
                Start(work);break;
            case "helper_resources":
                var resources=new[]{("388",100),("390",100),("771",100),("709",50),("382",50),
                    ("334",25),("335",25),("336",25),("337",10)};
                // One vanilla overflow menu retains every item that cannot fit.
                player.addItemsByMenuIfNecessary(resources.Select(pair=>ItemRegistry.Create("(O)"+pair.Item1,pair.Item2)).ToList());break;
            default:result=-1;break;
        }
        return true;
    }
    public void Publish(Action<string,object?> put)
    {
        put("helper.available",Allowed && Game1.activeClickableMenu==null ? 1 : 0);
        put("helper.energy",energy?1:0);put("helper.freeze",freeze?1:0);put("helper.speed",speed?1:0);
        put("helper.busy",jobs.Count>0?1:0);put("helper.done",done);put("helper.total",total);put("helper.result",result);
    }
}
#endif
