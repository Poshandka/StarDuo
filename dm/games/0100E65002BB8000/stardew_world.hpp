// SPDX-License-Identifier: GPL-3.0-or-later
// Touch input runs through the verified game's update and world handlers.
#pragma once
#include "../../host/dm_input.h"

extern "C" void mtl_companion_world_marker(uint64_t rect,int state,int strength) __attribute__((weak_import));
extern "C" void mtl_companion_camera_scene(uint64_t scene,uint64_t overlay,float x,float y,float w,float h) __attribute__((weak_import));

namespace stardew_world {
using namespace stardew_inventory;
using Clock=std::chrono::steady_clock;
static std::atomic<uint64_t> tapRequest,originalUpdate;
constexpr uint64_t tillRequest=UINT64_C(1)<<32;
static std::atomic<bool> manualMove,enabled,toolTargetHook;
enum ZoomPhase { ZoomBegin=1, ZoomChange, ZoomEnd, ZoomCancel };
struct ZoomInput {uint64_t revision=0; float scale=1; int phase=0;};
static std::mutex zoomMutex;
static ZoomInput zoomInput;
static void pinch(int phase,double scale) {
    std::lock_guard<std::mutex> lock(zoomMutex);
    if(phase==ZoomBegin)++zoomInput.revision;
    else if(phase!=ZoomCancel&&zoomInput.phase!=ZoomBegin&&zoomInput.phase!=ZoomChange)return;
    if(!std::isfinite(scale)||scale<=0)scale=zoomInput.scale;
    zoomInput.scale=float(std::clamp(scale,0.2,5.0));
    zoomInput.phase=phase;
}
#if TARGET_OS_SIMULATOR
static std::atomic<int> zoomReplay;
#endif
enum class Action { Walk, Blocked, Check, Talk, Chest, Axe, Pick, Hoe, Water, Weeds, Grass, Twig };
struct Tile {
    int x=0,y=0;
    Point vector() const {return {float(x),float(y)};}
    uint64_t packed() const {return uint64_t(uint32_t(x))|(uint64_t(uint32_t(y))<<32);}
    bool operator==(Tile other) const {return x==other.x&&y==other.y;}
    int distance(Tile other) const {return std::abs(x-other.x)+std::abs(y-other.y);}
};
struct Viewport {
    int x,y,w,h;
    bool valid() const {return w>0&&h>0&&w<=8192&&h<=8192;}
};
struct Camera {
    uint64_t revision=0;
    float start=1,visual=1,target=1,min=0.75f;
    int width=0,height=0;
    bool active=false,wide=false,committed=false;
    Clock::time_point previous{},ended{},release{};
    Viewport shown{};
};
static Camera camera;
struct Target {
    Tile tile;
    Action action=Action::Walk;
    uint64_t actor=0;
    int markerRise=0;
};
struct Walk {
    uint64_t player=0,location=0;
    std::vector<Tile> route;
    size_t next=0;
    int remaining=INT32_MAX;
    Clock::time_point progress{};
    Target target;
    bool replanned=false;
};
static Walk walk;
struct ToolSwing {
    uint64_t player=0,location=0,tool=0;
    Tile tile;
};
static thread_local ToolSwing toolSwing;
static Point targetToolLocation(uint64_t player,bool ignoreClick) {
    const auto base=baseAddress.load(std::memory_order_acquire);
    if(player==toolSwing.player&&invoke<uint64_t>(base,0x1220660,player)==toolSwing.location&&
       invoke<uint64_t>(base,0x13b8e20,player)==toolSwing.tool)
        return {float(toolSwing.tile.x*64+32),float(toolSwing.tile.y*64+32)};
    return invoke<Point>(base,0x1223aa0,player,ignoreClick);
}
struct Marker {
    uint64_t location=0,actor=0;
    Tile tile;
    int state=0,rise=0;
    Clock::time_point until{};
};
static Marker marker;

static Viewport viewport(uint64_t base) {return get<Viewport>(base+0xc95bbc0);}
static Viewport displayViewport(uint64_t base) {return camera.shown.valid()?camera.shown:viewport(base);}
static Tile characterTile(uint64_t base,uint64_t who) {
    auto tile=invoke<Point>(base,0x1220380,who); // Character.Tile
    return {int(tile.x),int(tile.y)};
}
static uint64_t npcAt(uint64_t location,int x,int y,uint64_t require=0) {
    auto npcs=p(location+0xb0); // GameLocation.characters (NetCollection<NPC>)
    auto list=npcs?p(npcs+0x58):0; // Live List<NPC>, used by getCharacterFromName
    int count=list?i(list+0x18):0;
    if(count<1||count>512)return 0;
    int distance=INT32_MAX;uint64_t hit=0;
    for(int index=0;index<count;index++){
        auto npc=element(list,index);
        if(!npc)continue;
        if(require){if(npc==require)return npc;continue;}
        auto positionRef=p(npc+0x58),vector=positionRef?p(positionRef+0x18):0;
        if(!vector)continue;
        auto position=get<Point>(vector+0x68);
        if(x<position.x-5||x>position.x+69||y<position.y-48||y>position.y+59)continue;
        int d=std::abs(x-int(position.x+32))+std::abs(y-int(position.y+12));
        if(d<distance){hit=npc;distance=d;}
    }
    return hit;
}
static uint64_t featureAt(uint64_t base,uint64_t location,Tile t) {
    auto features=p(location+0x148),dictionary=features?p(features+0x58):0;
    uint64_t field=0;
    if(!dictionary||!invoke<bool>(base,0xdd0d70,dictionary,&field,t.vector()))return 0;
    return menuCall<uint64_t>(features,0x210,field); // NetDictionary.GetFieldValue
}
static bool isTree(uint64_t base,uint64_t feature) {
    return p(feature)==base+0xc81f108||p(feature)==base+0xc81dba0;
}
static bool isDiggable(uint64_t base,uint64_t location,Tile t) {
    auto diggable=p(p(base+0xbb99380)),back=p(p(base+0xbb959a8)); // Interned game strings
    return diggable&&back&&menuCall<uint64_t>(location,0x810,t.x,t.y,diggable,back,false)!=0;
}
static bool inMap(uint64_t location,Tile t) {
    auto map=p(location+0x98);
    if(!map)return false;
    int w=i(map+0x58),h=i(map+0x5c);
    return t.x>=0&&t.y>=0&&w>0&&h>0&&w<=65536&&h<=65536&&t.x*64<w&&t.y*64<h;
}
static uint64_t solidObjectAt(uint64_t base,uint64_t location,Tile t) {
    return invoke<uint64_t>(base,0x1513550,location,t.x,t.y,true); // GetObjectAtTile
}
static uint64_t playerChest(uint64_t base,uint64_t object) {
    if(p(object)!=base+0xc7fe870)return 0; // Chest
    auto owned=p(object+0x260);
    return owned&&get<uint8_t>(owned+0x68)?object:0;
}
static uint64_t availableChestMutex(uint64_t base,uint64_t chest) {
    auto mutex=invoke<uint64_t>(base,0x1a0a310,chest); // Chest.GetMutex
    return mutex&&!invoke<bool>(base,0x198b530,mutex)?mutex:0; // NetMutex.IsLocked
}
static uint64_t chestAtTouch(uint64_t base,uint64_t location,Tile &tile,int x,int y) {
    auto object=solidObjectAt(base,location,tile);
    if(object)return playerChest(base,object);
    // The lid extends a little above the chest's occupied tile.
    Tile below{tile.x,tile.y+1};
    if(y-tile.y*64<36||x-tile.x*64<4||x-tile.x*64>=60||!inMap(location,below))return 0;
    auto chest=playerChest(base,solidObjectAt(base,location,below));
    if(chest)tile=below;
    return chest;
}
static bool openChest(uint64_t base,uint64_t location,Tile tile) {
    auto chest=playerChest(base,solidObjectAt(base,location,tile));
    auto mutex=chest?availableChestMutex(base,chest):0;
    auto callback=p(base+0xbbe5910); // Chest.checkForAction's opening delegate
    if(!mutex||!callback)return false;
    // Touch replaces didPlayerJustRightClick. Keep the game's own mutex
    // request and callback, which handle the lid, sound and inventory menu.
    auto opened=invoke<uint64_t>(base,0x16ba70,uint64_t(0),chest,callback);
    if(!opened)return false;
    invoke(base,0x198b430,mutex,opened,uint64_t(0)); // NetMutex.RequestLock
    return true;
}
static bool canStand(uint64_t base,uint64_t location,Tile t) {
    return inMap(location,t)&&invoke<bool>(base,0x14ddcb0,location,t.vector())&& // isTilePassable
           !solidObjectAt(base,location,t)&&
           !isTree(base,featureAt(base,location,t));
}
static Action debris(uint64_t base,uint64_t object) {
    if(p(object)!=base+0xc7f9ed8)return Action::Walk;
    if(invoke<bool>(base,0x19d49d0,object))return Action::Weeds; // Object.IsWeeds
    if(invoke<bool>(base,0x19d4a30,object))return Action::Twig; // Object.IsTwig
    if(invoke<bool>(base,0x19d4aa0,object))return Action::Pick; // Object.IsBreakableStone
    return Action::Walk;
}
static uint64_t hoeDirtAt(uint64_t base,uint64_t location,Tile t) {
    return invoke<uint64_t>(base,0x14fe870,location,t.vector()); // GetHoeDirtAtTile
}
static bool isDry(uint64_t dirt) {return dirt&&net(dirt,0x38)==0;}
static bool canHoe(uint64_t base,uint64_t location,Tile t) {
    return canStand(base,location,t)&&!featureAt(base,location,t)&&
           isDiggable(base,location,t)&&!menuCall<bool>(location,0x500,t.vector(),false,false,true); // IsTileOccupiedBy
}
static bool toolTarget(uint64_t base,uint64_t location,Tile t,Action action) {
    switch(action){
        case Action::Axe:return isTree(base,featureAt(base,location,t));
        case Action::Pick:case Action::Weeds:case Action::Twig:return debris(base,solidObjectAt(base,location,t))==action;
        case Action::Grass:return p(featureAt(base,location,t))==base+0xc81e050;
        case Action::Water:return isDry(hoeDirtAt(base,location,t));
        case Action::Hoe:return !hoeDirtAt(base,location,t)&&canHoe(base,location,t);
        default:return false;
    }
}
struct ToolSlot {uint64_t item=0;int index=-1;};
static int toolScore(uint64_t base,uint64_t item,Action action){
    if(!item)return 0;
    const auto type=p(item)-base;
    const bool axe=type==0xc820da0,pick=type==0xc825f98;
    switch(action){
        case Action::Axe:case Action::Twig:return axe?1:0;
        case Action::Pick:return pick?1:0;
        case Action::Hoe:return type==0xc823290?1:0;
        case Action::Water:return type==0xc828ba0&&invoke<int>(base,0x1b67330,item)>0?1:0;
        case Action::Weeds:case Action::Grass:
            if(type==0xc8244c0)return menuCall<bool>(item,0x560)?3:2; // MeleeWeapon.isScythe
            return action==Action::Weeds&&(axe||pick)?1:0;
        default:return 0;
    }
}
static ToolSlot findTool(uint64_t base,uint64_t player,Action action) {
    auto items=invoke<uint64_t>(base,0x13b4cd0,player); // Farmer.Items
    int count=std::min(std::clamp(net(player,0x570),0,bagSlotCount),inventoryCount(base,items));
    int selected=selectedSlot(base,player);
    ToolSlot best;int score=0;
    for(int slot=0;slot<count;slot++){
        auto item=inventoryItem(base,items,slot);
        int rank=toolScore(base,item,action);
        if(rank>score||(rank&&rank==score&&slot==selected)){best={item,slot};score=rank;}
    }
    return best;
}
static void cancelWalk() {walk={};}
static void setMarker(uint64_t location,Target target,bool allowed) {
    marker={location,target.actor,target.tile,allowed?1:-1,target.markerRise,Clock::now()+std::chrono::milliseconds(1450)};
}
static void publishMarker(uint64_t base,uint64_t location,bool canShow) {
    if(!mtl_companion_world_marker||!marker.state)return;
    auto now=Clock::now();
    if(!canShow||marker.location!=location||now>=marker.until){
        marker={};mtl_companion_world_marker(0,0,0);
        return;
    }
    auto view=displayViewport(base);
    if(!view.valid())return;
    auto tile=marker.tile;
    if(marker.actor&&npcAt(location,0,0,marker.actor))tile=characterTile(base,marker.actor);
    int x=tile.x*64-view.x,y=tile.y*64-view.y-marker.rise;
    auto normalize=[](int offset,int size){return uint64_t(std::clamp(offset,0,size))*65535/size;};
    auto left=normalize(x,view.w),top=normalize(y,view.h),right=normalize(x+64,view.w),bottom=normalize(y+64,view.h);
    if(right<=left||bottom<=top){mtl_companion_world_marker(0,0,0);return;}
    auto ms=std::chrono::duration_cast<std::chrono::milliseconds>(marker.until-now).count();
    mtl_companion_world_marker(left|(top<<16)|(right<<32)|(bottom<<48),marker.state,int(std::min<int64_t>(255,ms*255/300)));
}
static bool startWalk(uint64_t base,uint64_t player,uint64_t location,Tile end,Target target,bool replanned=false) {
    if(!canStand(base,location,end))return false;
    auto controller=invoke<uint64_t>(base,0x1a59020,uint64_t(0),player,location,end.packed(),-1,uint64_t(0),600);
    if(!controller||p(controller)!=base+0xc811f58)return false;
    auto stack=p(controller+0x20);
    const int count=i(stack?stack+0x18:0);
    if(count<=0||count>600)return false;
    // Stack<Point>.Peek uses the array at +0x10, with the next tile at
    // count-1. Copy the path without retaining the NPC controller or any
    // managed pointers to its route.
    auto array=p(stack+0x10),data=p(array?array+0x10:0),length=p(array?array+0x20:0);
    if(!data||!length||i(length)<count)return false;
    std::vector<Tile> route;
    route.reserve(count);
    for(int n=count-1;n>=0;n--){
        auto t=get<Tile>(data+8*n);
        if(!inMap(location,t)||(!route.empty()&&route.back().distance(t)!=1))return false;
        route.push_back(t);
    }
    if(!(route.back()==end))return false;
    walk={player,location,std::move(route),0,INT32_MAX,Clock::now(),target,replanned};
    return true;
}
static bool approach(uint64_t base,uint64_t player,uint64_t location,Tile from,Target target,bool replanned=false) {
    auto t=target.tile;
    std::array<Tile,4> adjacent{{{t.x,t.y+1},{t.x+1,t.y},{t.x,t.y-1},{t.x-1,t.y}}};
    std::stable_sort(adjacent.begin(),adjacent.end(),[&](Tile a,Tile b){return from.distance(a)<from.distance(b);});
    for(auto tile:adjacent)if(startWalk(base,player,location,tile,target,replanned))return true;
    return false;
}
static bool perform(uint64_t base,uint64_t player,uint64_t location,Tile from,Target target) {
    auto t=target.tile;
    if(from.distance(t)>1)return false;
    ToolSlot tool;
    if(target.action>=Action::Axe){
        if(!toolTargetHook.load(std::memory_order_acquire)||!toolTarget(base,location,t,target.action))return false;
        tool=findTool(base,player,target.action);
        if(!tool.item)return false;
        // Delay the actual selection until arrival. The stock setter updates
        // the active toolbar and leaves items in their original bag slots.
        int before=selectedSlot(base,player);
        selectSlot(base,player,tool.index);
        if(invoke<uint64_t>(base,0x13b8e20,player)!=tool.item){ // Farmer.CurrentTool
            selectSlot(base,player,before);
            return false;
        }
    }
    // Farmer.FacingDirection uses the same slot as the original controller.
    // Set the direction before the native action so interaction can halt
    // and animate the farmer's existing sprite.
    const int facing=t.x>from.x?1:t.x<from.x?3:t.y>from.y?2:0;
    if(!(t==from))menuCall(player,0xd0,facing);
    if(target.action==Action::Talk)
        return npcAt(location,0,0,target.actor)&&menuCall<bool>(target.actor,0x460,player,location); // NPC.checkAction
    if(target.action==Action::Chest)return openChest(base,location,t);
    if(target.action==Action::Check){
        auto v=viewport(base);
        return menuCall<bool>(location,0x570,t.packed(),Tile{v.x,v.y}.packed(),Tile{v.w,v.h}.packed(),player);
    }
    if(tool.item){
        const Point click{float(t.x*64+32),float(t.y*64+32)};
        std::memcpy(reinterpret_cast<void*>(player+0xfc),&click,sizeof click); // Character.lastClick
        toolSwing={player,location,tool.item,t};
        invoke(base,0x13d93e0,player); // Farmer.BeginUsingTool
        if(!invoke<bool>(base,0x13b8e00,player)){toolSwing={};return false;}
        // A basic tool may release itself from beginUsing. Release a
        // chargeable tool once at power zero, like a controller tap.
        if(invoke<bool>(base,0x13b8060,player))invoke(base,0x13d93f0,player);
        return true;
    }
    return false;
}
static bool worldInput(uint64_t base,uint64_t game) {
    return enabled.load(std::memory_order_acquire)&&i(base+0xc95c0d8)==3&&
           !p(base+activeMenuField)&&!p(base+0xc95c160)&&
           !get<uint8_t>(base+0xc95bdc4)&&!get<uint8_t>(base+0xc95bb60)&&!get<uint8_t>(game+0xeb);
}
enum class Progress { Moving, Arrived, Stuck };
static Progress steer(uint64_t base,uint64_t player) {
    auto foot=invoke<Point>(base,0x1223310,player); // centre of the farmer's collision box
    auto now=Clock::now();
    while(walk.next<walk.route.size()){
        auto t=walk.route[walk.next];
        const int dx=t.x*64+32-int(foot.x),dy=t.y*64+32-int(foot.y);
        if(std::abs(dx)<=8&&std::abs(dy)<=8){
            ++walk.next;walk.remaining=INT32_MAX;continue;
        }
        const int remaining=std::abs(dx)+std::abs(dy);
        if(remaining<walk.remaining){
            walk.remaining=remaining;walk.progress=now;
        }else if(now-walk.progress>std::chrono::milliseconds(1000))return Progress::Stuck;
        // At a turn, align the feet with the corridor before changing rows
        // or columns. Between waypoints keep the same full native stick.
        bool horizontal=std::abs(dx)>=std::abs(dy);
        dm_input_assist_stick(horizontal?(dx>0?DM_STICK_MAX:-DM_STICK_MAX):0,
                              horizontal?0:(dy>0?-DM_STICK_MAX:DM_STICK_MAX));
        return Progress::Moving;
    }
    return Progress::Arrived;
}
static void stepTap(uint64_t base,uint64_t game,uint64_t player,uint64_t location,uint64_t time) {
    auto request=tapRequest.exchange(0,std::memory_order_acq_rel);
    if(walk.route.empty()&&request<=1)return;
    if(request>1&&p(base+activeMenuField)){
        cancelWalk();
        if(!(request&tillRequest))mainMenuTap(base,game,uint16_t(request),uint16_t(request>>16));
        return;
    }
    auto sitting=p(player?player+0x750:0); // Farmer.isSitting
    if(!player||!location||!time||!worldInput(base,game)||
       !invoke<bool>(base,0x13b8de0,player)||invoke<bool>(base,0x13b8e00,player)||
       get<uint8_t>(player+0x650)||(sitting&&get<uint8_t>(sitting+0x68))||p(player+0x168)||
       manualMove.load(std::memory_order_acquire)||dm_input_manual_move()){
        cancelWalk();return;
    }
    if(request||walk.player!=player||walk.location!=location)cancelWalk();
    if(request){marker={};if(mtl_companion_world_marker)mtl_companion_world_marker(0,0,0);}
    // The stock controller jumps to its destination if the location has no farmer.
    auto farmers=p(location+0x118);
    if(!farmers||!invoke<bool>(base,0x1970c80,farmers)){cancelWalk();return;}
    if(request>1){
        auto v=displayViewport(base);
        if(!v.valid())return;
        const auto u=uint16_t(request),w=uint16_t(request>>16);
        // The world and HUD have separate scales. Reserve the corner HUD
        // and toolbar regardless of zoom.
        if((u>54800&&w<15200)||(u>60300&&w>46100)||(u>19300&&u<46200&&w<4300))return;
        int x=v.x+int(int64_t(v.w)*u/65535),y=v.y+int(int64_t(v.h)*w/65535);
        Tile clicked{int(std::floor(x/64.0)),int(std::floor(y/64.0))};
        Target target{clicked};
        if(!inMap(location,clicked)){setMarker(location,target,false);return;}
        auto from=characterTile(base,player);
        if(request&tillRequest){
            target.action=toolTarget(base,location,clicked,Action::Hoe)?Action::Hoe:Action::Blocked;
        }else if(auto actor=npcAt(location,x,y);actor&&invoke<bool>(base,0x19cb770,actor)){ // NPC.isVillager
            target={characterTile(base,actor),Action::Talk,actor};
        }else if(isTree(base,featureAt(base,location,clicked))){
            target.action=Action::Axe;
        }else if(auto chest=chestAtTouch(base,location,target.tile,x,y)){
            target.action=availableChestMutex(base,chest)?Action::Chest:Action::Blocked;
            target.markerRise=24;
        }else if(auto action=debris(base,solidObjectAt(base,location,clicked));action!=Action::Walk){
            target.action=action;
        }else if(p(featureAt(base,location,clicked))==base+0xc81e050){
            target.action=Action::Grass;
        }else if(menuCall<bool>(location,0x8e0,clicked.x,clicked.y,player)){ // isActionableTile
            target.action=Action::Check;
        }else{
            if(isDry(hoeDirtAt(base,location,clicked)))target.action=Action::Water;
        }
        if(target.action==Action::Blocked||(target.action>=Action::Axe&&!findTool(base,player,target.action).item)){
            setMarker(location,target,false);return;
        }
        const int distance=from.distance(target.tile);
        bool allowed=target.action==Action::Walk?(from==clicked||startWalk(base,player,location,clicked,target)):
            inMap(location,target.tile)&&(distance<=1&&!(distance==0&&target.action==Action::Grass)?perform(base,player,location,from,target):
            approach(base,player,location,from,target));
        setMarker(location,target,allowed);
        return;
    }
    if(walk.route.empty())return;
    auto target=walk.target;
    if(target.actor&&!npcAt(location,0,0,target.actor)){
        cancelWalk();target.actor=0;setMarker(location,target,false);return;
    }
    const auto progress=steer(base,player);
    if(progress==Progress::Moving){
        if(marker.state>0&&marker.location==location)marker.until=Clock::now()+std::chrono::milliseconds(900);
        return;
    }
    bool replanned=walk.replanned;
    cancelWalk();
    if(progress==Progress::Stuck){setMarker(location,target,false);return;}
    if(target.action==Action::Walk){
        if(!(characterTile(base,player)==target.tile))setMarker(location,target,false);
        return;
    }
    if(target.actor)target.tile=characterTile(base,target.actor);
    auto from=characterTile(base,player);
    if(target.actor&&!replanned&&from.distance(target.tile)>1&&inMap(location,target.tile)&&
       approach(base,player,location,from,target,true))return;
    setMarker(location,target,perform(base,player,location,from,target));
}
static void finishCamera() {
    auto seen=camera.revision;
    camera={};camera.revision=seen;
    if(mtl_companion_camera_scene)mtl_companion_camera_scene(0,0,0,0,1,1);
}
static void prepareCamera(uint64_t base,uint64_t game) {
    if(!mtl_companion_camera_scene)return;
    auto now=Clock::now();
#if TARGET_OS_SIMULATOR
    // An opt-in replay gives the simulator exactly the cumulative samples a
    // pinch would send. All frame and target changes still run in the game.
    static int replay=0;
    static Clock::time_point replayAt;
    if(int factor=zoomReplay.exchange(0);factor&&worldInput(base,game)){
        replay=factor;replayAt=now;pinch(ZoomBegin,1);
    }
    if(replay){
        double t=std::min(1.,std::chrono::duration<double>(now-replayAt).count()/.72);
        pinch(t==1?ZoomEnd:ZoomChange,std::pow(replay/1000.,t*t*(3-2*t)));
        if(t==1)replay=0;
    }
#endif
    ZoomInput input;
    {std::lock_guard<std::mutex> lock(zoomMutex);input=zoomInput;}
    if(!camera.active&&camera.revision==input.revision)return;
    auto options=p(game+0x90);
    const int width=i(game+0x7c),height=i(game+0x80);
    if(p(options)!=base+0xc811818||width<=0||height<=0){camera.revision=input.revision;finishCamera();return;}
    const float desired=invoke<float>(base,0x1a515d0,options); // Options.desiredBaseZoomLevel
    const float device=get<float>(game+0x54);
    if(!std::isfinite(desired)||desired<=0||!std::isfinite(device)||device<=0){
        camera.revision=input.revision;finishCamera();return;
    }
    auto set=[&](float zoom){
        if(std::fabs(desired-zoom)<=.0005f)return;
        invoke(base,0x1a51630,options,zoom); // Options.desiredBaseZoomLevel
        auto table=p(p(game)+8);
        if(p(table+0xc0)!=base+0x1446120||get<uint8_t>(table+0xc8))return;
        // Game1.Update normally copies desired zoom to zoomLevel, sets
        // forceSnapOnNextViewportUpdate and requests a client-size event.
        // That event uses the fixed swapchain dimensions. Perform the same
        // update with the already negotiated drawable aspect instead.
        std::memcpy(reinterpret_cast<void*>(options+0x58),&zoom,sizeof zoom);
        *reinterpret_cast<uint8_t*>(base+0xc95c310)=1;
        invoke(base,0x1446120,game,width,height); // Game1.SetWindowSize
    };
    if(!worldInput(base,game)||input.phase==ZoomCancel||(camera.active&&(width!=camera.width||height!=camera.height))){
        if(camera.active&&!camera.committed)set(camera.start);
        camera.revision=input.revision;finishCamera();
        return;
    }
    if(camera.revision!=input.revision){
        float start=camera.active?camera.visual:desired;
        // The native backing may be wider than the current visible scene.
        // Limit its size using both Metal backends' scene texture budget.
        float minimum=std::min(1.65f,std::max({.75f,width/(4095.f*device),height/(2879.f*device)}));
        camera={};camera.revision=input.revision;camera.active=true;camera.start=start;
        camera.visual=camera.target=start;camera.previous=now;camera.width=width;camera.height=height;camera.min=minimum;
    }
    if(camera.committed){
        if(now>=camera.release)finishCamera();
        return;
    }
    camera.target=std::clamp(camera.start*input.scale,camera.min,1.65f);
    if(camera.target<desired-.001f&&!camera.wide){
        // At most one allocation during the pinch, and only when the user
        // needs pixels beyond the current view. Zoom-in crops in place.
        camera.wide=true;set(camera.min);
    }
    double dt=std::clamp(std::chrono::duration<double>(now-camera.previous).count(),0.,.055);
    camera.previous=now;
    camera.visual+=float((camera.target-camera.visual)*-std::expm1(-dt/.028));
    if(input.phase==ZoomEnd&&camera.ended==Clock::time_point{})camera.ended=now;
    if(camera.ended!=Clock::time_point{}&&(std::fabs(camera.target-camera.visual)<.0015f||now-camera.ended>std::chrono::milliseconds(160))){
        camera.visual=camera.target;
        camera.committed=true;camera.release=now+std::chrono::milliseconds(220);
        // Retire the wide backing once the final native view is ready.
        if(std::fabs(camera.target-desired)>.0015f)set(camera.target);
    }
}
static void presentCamera(uint64_t base,uint64_t game,uint64_t location) {
    if(!camera.active||!mtl_companion_camera_scene)return;
    auto scene=p(game+0xd0),overlay=p(game+0xd8),options=p(game+0x90);
    auto a=serial(scene),b=serial(overlay);
    auto view=viewport(base);
    if(!a||!b||!view.valid()||p(options)!=base+0xc811818)return;
    const float backing=get<float>(options+0x58);
    if(!std::isfinite(backing)||backing<=0||camera.visual<=0)return;
    const float actual=backing*get<float>(game+0x54);
    if(actual<=0||!std::isfinite(actual)||std::abs(i(scene+0x58)-camera.width/actual)>2||
       std::abs(i(scene+0x5c)-camera.height/actual)>2)return;
    const float span=std::clamp(backing/camera.visual,0.4f,1.f);
    const int w=std::max(1,int(std::lround(view.w*span))),h=std::max(1,int(std::lround(view.h*span)));
    int x=(view.w-w)/2,y=(view.h-h)/2;
    if(span<1){
        // Preserve the stock clamp at the ends of large maps. Small rooms
        // keep their centered camera instead of exposing new black borders.
        auto map=p(location?location+0x98:0),player=p(base+0xc95bb50);
        if(map&&player){
            auto foot=invoke<Point>(base,0x1223310,player);
            auto edge=[](int origin,int full,int visible,int extent,float actor){
                int centered=(full-visible)/2;
                if(extent<full||!std::isfinite(actor))return centered;
                if(origin>1&&origin+full<extent-1)return centered;
                return std::clamp(std::clamp(int(actor)-visible/2,0,extent-visible)-origin,0,full-visible);
            };
            x=edge(view.x,view.w,w,i(map+0x58),foot.x);
            y=edge(view.y,view.h,h,i(map+0x5c),foot.y);
        }
    }
    camera.shown={view.x+x,view.y+y,w,h};
    mtl_companion_camera_scene(a,b,float(x)/view.w,float(y)/view.h,float(w)/view.w,float(h)/view.h);
}
static void update(uint64_t game,uint64_t time) {
    auto base=baseAddress.load(std::memory_order_acquire);
    auto player=p(base+0xc95bb50);
    if(toolSwing.player&&(toolSwing.player!=player||toolSwing.location!=p(game+0x30)||
       !invoke<bool>(base,0x13b8e00,player)))toolSwing={};
    prepareCamera(base,game);
    auto menu=p(base+activeMenuField);
    bool confirm=dm_input_confirm_frame(p(menu)==base+dialogueType);
    if(confirm)confirmDialogue(base,menu);
    stepTap(base,game,player,p(game+0x30),time);
    invoke(originalUpdate.load(std::memory_order_acquire),0,game,time);
    dm_input_confirm_end();
    dm_input_assist_stick(0,0);
    auto location=p(game+0x30);
    presentCamera(base,game,location);
    publishMarker(base,location,enabled.load(std::memory_order_acquire)&&i(base+0xc95c0d8)==3&&!get<uint8_t>(base+0xc95bb60));
}
}
