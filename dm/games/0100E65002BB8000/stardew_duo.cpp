// SPDX-License-Identifier: GPL-3.0-or-later
// Stardew Valley 1.6.15.13, BRUTE reflection layouts. No game code or art is bundled.
// All offsets and call entries are restricted to the verified main build.
// Interactive menus run their original handlers on the main guest thread.
#include "core/mods/dsmod_module_extensions.h"
#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <cstdio>
#include <cmath>
#include <string>
#include <vector>
#include <TargetConditionals.h>
#include "stardew_art.hpp"
#include "stardew_inventory.hpp"
#include "stardew_world.hpp"

extern "C" void mtl_companion_ui_insets_enabled(int enabled) __attribute__((weak_import));
extern "C" void mtl_companion_scaled_scene_enabled(int enabled) __attribute__((weak_import));
extern "C" void dm_stardew_camera_gesture(int phase,double scale);
extern "C" void dm_stardew_world_tap(uint16_t x,uint16_t y);

namespace {
constexpr const char *build = "e7f845093e8cbc68dacf011ccb620d66";
static std::atomic<uint64_t> originalBufferPredicate;
static std::atomic<bool> expandedRender;
static uint64_t renderOnBuffer(uint64_t game) {
    if(expandedRender.load(std::memory_order_acquire))return 1;
    auto original=reinterpret_cast<uint64_t(*)(uint64_t)>(originalBufferPredicate.load(std::memory_order_acquire));
    return original?original(game):0;
}
static void drawScreenFade(uint64_t game,uint64_t time,uint64_t scene) {
    using namespace stardew_inventory;
    const auto base=baseAddress.load(std::memory_order_acquire);
    auto original=[&]{invoke(base,0x1486740,game,time,scene);};
    if(!expandedRender.load(std::memory_order_acquire)||!mtl_companion_ui_fade){original();return;}
    const auto fade=p(base+0xc95be20); // Game1.screenFade
    if(!fade||(!get<uint8_t>(fade+0x10)&&!get<uint8_t>(fade+0x12))||get<uint8_t>(game+0xeb)){
        original();return;
    }
    const auto device=invoke<uint64_t>(base,0x15899c0,game);
    if(!device){original();return;}
    // DrawScreenFade enters UI mode before reading GraphicsDevice.Viewport.
    // That entry can replace the scene binding and reset the viewport. Enter
    // the same nested scope first so the dimensions and fade belong to the
    // surface the original draw actually writes.
    invoke(base,0x1447280); // Game1.PushUIMode
    const auto bindings=p(device+0x118);
    const auto target=bindings&&i(device+0x110)==1?p(p(bindings+0x10)):0;
    const int width=target?i(target+0x58):0,height=target?i(target+0x5c):0;
    if(width<1||height<1||width>4096||height>2880){
        original();invoke(base,0x14475c0);return;
    }
    // The native pass uses GraphicsDevice.Viewport.Bounds. That rectangle
    // may be smaller than the offscreen target after a viewport change.
    const auto view=get<std::array<int,6>>(device+0x10);
    auto full=view;
    full[0]=full[1]=0;full[2]=width;full[3]=height;
    if(full!=view)invoke(base,0xaf770,device,full.data()); // GraphicsDevice.Viewport setter
    original();
    if(full!=view)invoke(base,0xaf770,device,view.data());
    if(target==p(game+0xd8)){
        float alpha=get<float>(fade+0x14);
        if(!get<uint8_t>(base+0xc95c0d8))alpha=1-alpha;
        if(std::isfinite(alpha)&&alpha>0){
            const auto black=invoke<uint32_t>(base,0x59710);
            const auto color=invoke<uint32_t>(base,0x5a600,black,std::min(1.f,alpha));
            mtl_companion_ui_fade(float(color>>24)/255.f);
        }
    }
    invoke(base,0x14475c0); // Game1.PopUIMode
}
struct TodayGroup { int kind=0,count=0;std::string source,item; };
struct State {
    EdenDsmodHostApi h{};EdenDsmodHostWriteApi writer{};
    int page=0,speedBase=0;uint64_t openedAt=0,ownedMenu=0,menuCall=0,speedField=0;
    bool freeze=false,infiniteEnergy=false,fastWalk=false,heal=false;
    bool menuSwitch=false,sawMenu=false,menuFinished=false,tabApplied=false,achievementApplied=false;
    uint64_t location=0,furniture=0,previewCall=0,placeCall=0;
    uint64_t removeCall=0,removeLocation=0,removeFurniture=0,removeGuid[2]{};int removeStage=0;
    int furnitureSlot=-1,previewX=0,previewY=0;bool placementValid=false,commitPlacement=false;
    std::vector<uint64_t> furnitureList;
    std::vector<EdenDsmodGuestCall> helperJobs;
    std::vector<uint64_t> helperRequests;
    std::vector<std::pair<uint64_t,int>> packItems;
    std::vector<std::pair<uint64_t,int>> friendshipBefore;
    size_t helperNext=0,packIndex=0;
    uint64_t helperPlayer=0,packCall=0,packList=0,friendCall=0;
    bool maxFriends=false;
    uint64_t viewportCall=0,lastScene=UINT64_MAX;bool bufferHook=false,worldHook=false,fadeHook=false,toolHook=false;
    int64_t presentationGeneration=0;
    std::array<uint64_t,8> previewIdentity{};
    int64_t previewRevision=0;
    uint64_t fishingHeldMenu=0;
    uint64_t todayLocation=0,todayTick=0;
    int todayMachines=0,todayCrops=0,todayDry=0;
    bool todayDetailed=false;
    std::vector<TodayGroup> todayGroups;
    std::map<std::string,std::string> todayNames;
    std::map<std::string,std::map<std::string,std::string>> todayStrings;
    int packStage=0,helperDone=0,helperTotal=0,helperResult=0;bool inventoryHook=false;
    unsigned menuHooks=0;
    stardew_art::TextRenderer text;

};
template<class T> T read(const EdenDsmodHostApi *h,uint64_t address) {
    T v{};
    if(address && h->is_mapped(h->userdata,address,sizeof v))
        h->read_memory(h->userdata,address,&v,sizeof v);
    return v;
}
uint64_t ptr(const EdenDsmodHostApi *h,uint64_t address) {return read<uint64_t>(h,address);}
int integer(const EdenDsmodHostApi *h,uint64_t address) {return read<int32_t>(h,address);}
uint64_t worldMenu(const EdenDsmodHostApi *h){
    auto scope=stardew_inventory::journalScope.load(std::memory_order_acquire);
    if(scope&1)return 0;
    auto menu=ptr(h,h->main_base+stardew_inventory::activeMenuField);
    return scope==stardew_inventory::journalScope.load(std::memory_order_acquire)?menu:0;
}
int netInt(const EdenDsmodHostApi *h,uint64_t owner,unsigned offset) {
    auto p=ptr(h,owner+offset);return p ? integer(h,p+0x68):0;
}
std::string utf8(std::u16string_view u) {
    std::string out;
    for(size_t i=0;i<u.size();i++) {
        uint32_t c=u[i];
        if(c>=0xd800 && c<=0xdbff && i+1<u.size() && u[i+1]>=0xdc00 && u[i+1]<=0xdfff)
            c=0x10000+((c-0xd800)<<10)+(u[++i]-0xdc00);
        else if(c>=0xd800 && c<=0xdfff)c=0xfffd;
        if(c<0x80)out+=char(c);
        else if(c<0x800){out+=char(0xc0|(c>>6));out+=char(0x80|(c&63));}
        else if(c<0x10000){out+=char(0xe0|(c>>12));out+=char(0x80|((c>>6)&63));out+=char(0x80|(c&63));}
        else{out+=char(0xf0|(c>>18));out+=char(0x80|((c>>12)&63));out+=char(0x80|((c>>6)&63));out+=char(0x80|(c&63));}
    }return out;
}
std::string text(const EdenDsmodHostApi *h,uint64_t p) {
    int n=p ? integer(h,p+0x10):0;
    if(n<0 || n>256)return {};
    std::array<char16_t,256> u{};
    if(n && !h->read_memory(h->userdata,p+0x14,u.data(),n*2))return {};
    return utf8(std::u16string_view(u.data(),n));
}
std::string netText(const EdenDsmodHostApi *h,uint64_t owner,unsigned offset) {
    auto p=ptr(h,owner+offset);return p ? text(h,ptr(h,p+0x68)):std::string{};
}
void publish(const EdenDsmodHostApi *h,const char *key,int64_t v) {h->publish_i64(h->userdata,key,v);}
void publishText(const EdenDsmodHostApi *h,const char *key,const std::string &v) {h->publish_text(h->userdata,key,v.c_str());}
EdenDsmodBool supports(const char *id) {return id && !std::strcmp(id,build);}
uint64_t call(State &s,uint64_t target,std::initializer_list<uint64_t> args) {
    if(!s.h.queue_guest_call)return 0;
    EdenDsmodGuestCall c{};c.struct_size=sizeof c;c.target=target;
    std::copy_n(args.begin(),std::min<size_t>(8,args.size()),c.args);
    return s.h.queue_guest_call(s.h.userdata,&c);
}
uint64_t virtualCall(State &s,uint64_t owner,unsigned slot,std::initializer_list<uint64_t> args={}) {
    auto *h=&s.h;auto type=ptr(h,owner),table=ptr(h,type+8),target=ptr(h,table+slot);
    if(!owner||!table||target<h->main_base||target-h->main_base>=h->main_size)return 0;
    EdenDsmodGuestCall c{};c.struct_size=sizeof c;c.target=target;c.args[0]=owner+read<uint8_t>(h,table+slot+8);
    std::copy_n(args.begin(),std::min<size_t>(7,args.size()),c.args+1);
    return h->queue_guest_call?h->queue_guest_call(h->userdata,&c):0;
}
uint64_t previewFurniture(State &s,int x,int y) {
    auto *h=&s.h;auto table=ptr(h,ptr(h,s.furniture)+8);
    if(!table||!h->queue_guest_call)return 0;
    EdenDsmodGuestCall c{};c.struct_size=sizeof c;c.flags=1;c.target=ptr(h,table+0x2f0);
    c.args[0]=s.furniture+read<uint8_t>(h,table+0x2f8);c.args[1]=s.location;
    float fx=float(x),fy=float(y);uint32_t xb,yb;std::memcpy(&xb,&fx,4);std::memcpy(&yb,&fy,4);c.args[6]=xb;c.args[7]=yb;
    s.previewX=x;s.previewY=y;s.placementValid=false;
    return s.previewCall=h->queue_guest_call(h->userdata,&c);
}
std::vector<uint64_t> netItems(const EdenDsmodHostApi *h,uint64_t list,int limit=512) {
    int count=list?netInt(h,list,0x50):0;if(count<0||count>limit)return {};
    auto refs=ptr(h,list+0x58),root=ptr(h,refs+0x68),managed=ptr(h,root+0x58),array=ptr(h,managed+0x10),data=ptr(h,array+0x10);
    if(!data||integer(h,managed+0x18)<count)return {};
    std::vector<uint64_t> items(count);if(count&&!h->read_memory(h->userdata,data,items.data(),count*8))return {};
    for(auto &p:items)p=ptr(h,p+0x68);return items;
}
std::vector<uint64_t> managedItems(const EdenDsmodHostApi *h,uint64_t list,int limit=512) {
    int count=list?integer(h,list+0x18):0;if(count<0||count>limit)return {};
    auto array=ptr(h,list+0x10),data=ptr(h,array+0x10);if(!data)return {};
    std::vector<uint64_t> items(count);if(count&&!h->read_memory(h->userdata,data,items.data(),count*8))return {};
    return items;
}
// BRUTE's dictionary uses parallel hash, key and value arrays. The high bit
// marks occupied entries; removed slots may retain stale object references.
std::vector<std::pair<uint64_t,uint64_t>> dictionary(const EdenDsmodHostApi *h,uint64_t dict) {
    int count=dict?integer(h,dict+0x40):0;if(count<=0||count>32768)return {};
    auto hashes=ptr(h,ptr(h,dict+0x18)+0x10),keys=ptr(h,ptr(h,dict+0x20)+0x10),values=ptr(h,ptr(h,dict+0x28)+0x10);
    if(!hashes||!keys||!values)return {};
    std::vector<uint64_t> hash(count),key(count),value(count);
    const size_t size=size_t(count)*sizeof(uint64_t);
    if(!h->read_memory(h->userdata,hashes,hash.data(),size)||!h->read_memory(h->userdata,keys,key.data(),size)||
       !h->read_memory(h->userdata,values,value.data(),size)||integer(h,dict+0x40)!=count)return {};
    std::vector<std::pair<uint64_t,uint64_t>> result;
    result.reserve(count);
    for(int i=0;i<count;i++)if(hash[i]&0x80000000u)result.emplace_back(key[i],value[i]);
    return result;
}
std::string todayLabel(State& s,std::string id,bool big){
    if(id.rfind("(BC)",0)==0){big=true;id.erase(0,4);}
    else if(id.rfind("(O)",0)==0)id.erase(0,3);
    if(id.empty())return {};
    const auto cacheKey=(big?"(BC)":"(O)")+id;
    if(auto cached=s.todayNames.find(cacheKey);cached!=s.todayNames.end())return cached->second;
    auto *h=&s.h;
    auto entries=dictionary(h,ptr(h,h->main_base+(big?0xc95bf58:0xc95bfb0)));
    auto data=std::find_if(entries.begin(),entries.end(),[&](auto entry){return text(h,entry.first)==id;});
    if(data==entries.end()||!data->second)return {};
    auto name=text(h,ptr(h,data->second+0x18)); // ObjectData or BigCraftableData.DisplayName
    constexpr std::string_view prefix="[LocalizedText ";
    if(name.rfind(prefix,0)==0&&name.back()==']'){
        auto ref=name.substr(prefix.size(),name.size()-prefix.size()-1);
        auto colon=ref.find(':');
        auto asset=ref.substr(0,colon);
        std::replace(asset.begin(),asset.end(),'\\','/');
        if(colon!=ref.npos&&asset.rfind("Strings/",0)==0&&asset.size()<64&&
           asset.find_first_not_of("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-/")==asset.npos){
            auto [cached,fresh]=s.todayStrings.try_emplace(asset);
            if(fresh&&!stardew_art::stringTable(h,"Content/"+asset+".zh-CN.xnb",cached->second))
                stardew_art::stringTable(h,"Content/"+asset+".xnb",cached->second);
            auto found=cached->second.find(ref.substr(colon+1));
            name=found==cached->second.end()?std::string{}:found->second;
        }else name.clear();
    }
    if(name.empty())name=text(h,ptr(h,data->second+0x10)); // Name fallback
    return s.todayNames.emplace(cacheKey,std::move(name)).first->second;
}
void todaySample(State &s,uint64_t location,bool detail) {
    auto *h=&s.h;auto base=h->main_base,now=h->get_tick(h->userdata);
    if(!location){s.todayLocation=0;publish(h,"stardew.today.ready",0);return;}
    if(s.todayLocation!=location||s.todayDetailed!=detail||now-s.todayTick>=850){
        s.todayLocation=location;s.todayTick=now;
        s.todayDetailed=detail;s.todayGroups.clear();
        s.todayMachines=s.todayCrops=s.todayDry=0;
        auto flag=[&](uint64_t object,unsigned field){return read<uint8_t>(h,ptr(h,object+field)+0x68)!=0;};
        auto group=[&](int kind,std::string source,std::string item){
            if(source.empty()&&item.empty())return;
            auto row=std::find_if(s.todayGroups.begin(),s.todayGroups.end(),[&](const auto& entry){
                return entry.kind==kind&&entry.source==source&&entry.item==item;
            });
            if(row!=s.todayGroups.end())++row->count;
            else if(s.todayGroups.size()<48)s.todayGroups.push_back({kind,1,std::move(source),std::move(item)});
        };
        auto addDirt=[&](uint64_t dirt){
            auto crop=ptr(h,ptr(h,dirt+0x30)+0x68);
            if(!crop||flag(crop,0x80))return; // dead
            int phases=netInt(h,ptr(h,crop+0x18),0x50); // phaseDays.Count
            bool ripe=phases>0&&netInt(h,crop,0x30)>=phases-1&&(!flag(crop,0x68)||netInt(h,crop,0x40)<=0);
            if(ripe){
                ++s.todayCrops;
                if(detail)group(1,{},todayLabel(s,netText(h,crop,0x38),false));
            }else if(netInt(h,dirt,0x38)==0){
                ++s.todayDry;
                if(detail)group(2,{},todayLabel(s,netText(h,crop,0x38),false));
            }
        };
        for(auto entry:dictionary(h,ptr(h,ptr(h,location+0x148)+0x58))){
            auto feature=ptr(h,entry.second+0x68);
            if(ptr(h,feature)==base+0xc81e2c0)addDirt(feature); // HoeDirt
        }
        for(auto entry:dictionary(h,ptr(h,ptr(h,location+0xb8)+0x58))){
            auto object=ptr(h,entry.second+0x68);
            if(!object)continue;
            if(ptr(h,object)==base+0xc805340)addDirt(ptr(h,ptr(h,object+0x218)+0x68)); // IndoorPot
            auto product=flag(object,0x100)&&flag(object,0x118)?ptr(h,ptr(h,object+0x138)+0x68):0;
            if(product){
                ++s.todayMachines;
                if(detail)group(0,todayLabel(s,netText(h,object,0x70),true),
                                todayLabel(s,netText(h,product,0x70),flag(product,0x100)));
            }
        }
    }
    publish(h,"stardew.today.ready",1);
    publish(h,"stardew.today.machines",s.todayMachines);
    publish(h,"stardew.today.crops",s.todayCrops);
    publish(h,"stardew.today.dry",s.todayDry);
    if(detail){
        publish(h,"stardew.today.count",s.todayGroups.size());
        for(size_t n=0;n<s.todayGroups.size();n++){
            const auto& row=s.todayGroups[n];char key[64];
            std::snprintf(key,sizeof key,"stardew.today.%zu.kind",n);publish(h,key,row.kind);
            std::snprintf(key,sizeof key,"stardew.today.%zu.count",n);publish(h,key,row.count);
            std::snprintf(key,sizeof key,"stardew.today.%zu.source",n);publishText(h,key,row.source);
            std::snprintf(key,sizeof key,"stardew.today.%zu.item",n);publishText(h,key,row.item);
        }
    }
}
bool chestMenu(const EdenDsmodHostApi *h,uint64_t menu,uint64_t type) {
    using namespace stardew_inventory;
    return type==h->main_base+itemGrabType&&integer(h,menu+itemGrabSource)==chestSource&&!read<uint8_t>(h,menu+shippingBin);
}
bool helperBusy(const State &s) {return s.packCall||s.packStage||s.helperNext<s.helperJobs.size()||!s.helperRequests.empty();}
void helperJob(State &s,uint64_t target,std::initializer_list<uint64_t> args) {
    EdenDsmodGuestCall c{};c.struct_size=sizeof c;c.target=target;
    std::copy_n(args.begin(),std::min<size_t>(8,args.size()),c.args);s.helperJobs.push_back(c);
}
void helperVirtualJob(State &s,uint64_t owner,unsigned slot) {
    auto *h=&s.h;auto table=ptr(h,ptr(h,owner)+8);auto target=ptr(h,table+slot);
    if(owner&&table&&target>=h->main_base&&target-h->main_base<h->main_size)
        helperJob(s,target,{owner+read<uint8_t>(h,table+slot+8)});
}
bool startHelper(State &s,const char *name) {
    auto *h=&s.h;auto base=h->main_base;auto player=ptr(h,base+0xc95bb50);
    if(helperBusy(s)||!player||integer(h,base+0xc95c0d8)!=3||integer(h,base+0xc95c0f8)!=0||worldMenu(h))return false;
    s.helperJobs.clear();s.helperRequests.clear();s.helperNext=0;s.helperDone=0;s.helperTotal=0;s.helperResult=0;s.helperPlayer=player;s.friendCall=0;s.maxFriends=false;
    if(!std::strcmp(name,"helper_water"))helperJob(s,base+0x12c45e0,{});
    else if(!std::strcmp(name,"helper_friends")){
        // Original FriendAll accepts missing optional arguments and defaults to
        // 2,500 points. It creates friendship records for all current villagers.
        s.maxFriends=true;s.friendshipBefore.clear();
        for(auto entry:dictionary(h,ptr(h,ptr(h,player+0x6d8)+0x58))){
            auto friendship=ptr(h,entry.second+0x68);if(friendship)s.friendshipBefore.emplace_back(friendship,netInt(h,friendship,0x10));
        }
        helperJob(s,base+0x12c37a0,{0,0});
    }else if(!std::strcmp(name,"helper_skills")){
        auto xp=managedItems(h,ptr(h,ptr(h,player+0x1d8)+0x58),8);
        constexpr unsigned offsets[]={0x538,0x558,0x550,0x540,0x548};
        if(xp.size()<5)return false;
        for(int i=0;i<5;i++){
            int level=netInt(h,player,offsets[i]);
            if(level<0||level>=10)continue;
            int needed=integer(h,base+0x98b3ef4+level*4)-integer(h,xp[i]+0x68);
            if(needed>0)helperJob(s,base+0x13c1be0,{player,(uint64_t)i,(uint64_t)needed});
        }
    }else if(!std::strcmp(name,"helper_grow")){
        auto location=ptr(h,ptr(h,base+0xc95c228)+0x30);
        std::vector<uint64_t> crops;
        auto add=[&](uint64_t dirt){auto crop=ptr(h,ptr(h,dirt+0x30)+0x68);if(crop&&std::find(crops.begin(),crops.end(),crop)==crops.end())crops.push_back(crop);};
        for(auto entry:dictionary(h,ptr(h,ptr(h,location+0x148)+0x58))){
            auto feature=ptr(h,entry.second+0x68);if(ptr(h,feature)==base+0xc81e2c0)add(feature);
        }
        for(auto entry:dictionary(h,ptr(h,ptr(h,location+0xb8)+0x58))){
            auto object=ptr(h,entry.second+0x68);if(ptr(h,object)==base+0xc805340)add(ptr(h,ptr(h,object+0x218)+0x68));
        }
        for(auto crop:crops)helperVirtualJob(s,crop,0x70);
    }else if(!std::strcmp(name,"helper_resources")){
        static const std::array<std::pair<const char*,int>,9> resources={{{"388",100},{"390",100},{"771",100},{"709",50},{"382",50},{"334",25},{"335",25},{"336",25},{"337",10}}};
        auto entries=dictionary(h,ptr(h,base+0xc95bfb0));s.packItems.clear();s.packIndex=0;s.packList=0;
        for(auto resource:resources){
            auto found=std::find_if(entries.begin(),entries.end(),[&](auto entry){return text(h,entry.first)==resource.first;});
            if(found==entries.end())return false;s.packItems.emplace_back(found->first,resource.second);
        }
        s.packStage=1;s.packCall=call(s,base+0xd81620,{0});s.helperTotal=int(s.packItems.size());
        if(!s.packCall){s.packStage=0;return false;}return true;
    }else return false;
    s.helperTotal=int(s.helperJobs.size());if(!s.helperTotal)s.helperResult=2;
    return true;
}
void helperResult(State &s,const EdenDsmodGuestResult &result) {
    auto request=std::find(s.helperRequests.begin(),s.helperRequests.end(),result.request_id);
    if(request!=s.helperRequests.end()){
        s.helperRequests.erase(request);++s.helperDone;if(result.flags)s.helperResult=-1;
        if(result.request_id==s.friendCall&&!result.flags){
            // The original friend-all route applies normal dating/language
            // caps. Finish through Friendship.Points for at least ten hearts,
            // preserving existing spouse or other higher friendship values.
            for(auto entry:dictionary(&s.h,ptr(&s.h,ptr(&s.h,s.helperPlayer+0x6d8)+0x58))){
                auto friendship=ptr(&s.h,entry.second+0x68);
                if(!friendship)continue;int wanted=2500;
                for(auto previous:s.friendshipBefore)if(previous.first==friendship)wanted=std::max(wanted,previous.second);
                if(netInt(&s.h,friendship,0x10)<wanted)helperJob(s,s.h.main_base+0x143c210,{friendship,(uint64_t)wanted});
            }
            s.helperTotal=int(s.helperJobs.size());s.friendCall=0;
        }
        if(!helperBusy(s)&&s.helperResult==0)s.helperResult=1;
    }
    if(result.request_id!=s.packCall||!s.packCall)return;
    s.packCall=0;auto base=s.h.main_base;
    if(result.flags||(s.packStage<=2&&!result.address)){s.packStage=0;s.helperResult=-1;return;}
    if(s.packStage==1){s.packList=result.address;s.packStage=2;}
    else if(s.packStage==2){s.packStage=3;s.packCall=call(s,base+0xd81890,{s.packList,result.address});}
    else if(s.packStage==3){++s.packIndex;++s.helperDone;s.packStage=2;}
    else if(s.packStage==4){s.packStage=0;s.helperResult=1;return;}
    if(!s.packCall&&s.packStage==2){
        if(s.packIndex<s.packItems.size()){
            auto resource=s.packItems[s.packIndex];s.packCall=call(s,base+0x15b98c0,{resource.first,(uint64_t)resource.second,0,1});
        }else{
            // One original item-receive menu handles every overflow item. Never
            // overwrite successive menus or discard a full backpack's excess.
            s.packStage=4;s.packCall=call(s,base+0x13cd660,{s.helperPlayer,s.packList,0,0});
        }
    }
    if(!s.packCall){s.packStage=0;s.helperResult=-1;}
}
void furnitureSample(State &s,uint64_t player) {
    auto *h=&s.h;auto base=h->main_base;auto game=ptr(h,base+0xc95c228),location=ptr(h,game+0x30);
    if(location!=s.location){s.furniture=0;s.location=location;s.furnitureSlot=-1;s.previewCall=0;}
    auto collection=ptr(h,location+0x2a8);s.furnitureList=managedItems(h,ptr(h,collection+0x58));
    publish(h,"stardew.room.count",s.furnitureList.size());publish(h,"stardew.room.selected",s.furniture!=0);
    publish(h,"stardew.room.valid",s.placementValid);publish(h,"stardew.room.tileX",s.previewX);publish(h,"stardew.room.tileY",s.previewY);
    publishText(h,"stardew.room.name",netText(h,location,0x1a8));
    auto map=ptr(h,location+0x98);publish(h,"stardew.room.mapW",integer(h,map+0x58));publish(h,"stardew.room.mapH",integer(h,map+0x5c));
    for(int i=0;i<4;i++){char key[50];std::snprintf(key,sizeof key,"stardew.room.%s",std::array<const char*,4>{"x","y","w","h"}[i]);publish(h,key,integer(h,base+0xc95bbc0+i*4));}
    for(size_t i=0;i<s.furnitureList.size();i++){
        auto item=s.furnitureList[i];auto rect=ptr(h,item+0x240);char key[70];
        for(int k=0;k<4;k++){std::snprintf(key,sizeof key,"stardew.furniture.%zu.%s",i,std::array<const char*,4>{"sx","sy","sw","sh"}[k]);publish(h,key,integer(h,rect+0x68+k*4));}
    }
    if(s.furniture){
        bool present=s.furnitureSlot<0?std::find(s.furnitureList.begin(),s.furnitureList.end(),s.furniture)!=s.furnitureList.end():true;
        if(!present){s.furniture=0;s.previewCall=0;return;}
        auto bounds=ptr(h,s.furniture+0x158);
        publish(h,"stardew.room.itemW",std::clamp(integer(h,bounds+0x70),64,1024));
        publish(h,"stardew.room.itemH",std::clamp(integer(h,bounds+0x74),64,1024));
        publishText(h,"stardew.room.itemName",netText(h,s.furniture,0x60));
    }
    (void)player;
}
template<class T> bool store(State &s,uint64_t address,T value) {
    if(!s.writer.write_batch||!address)return false;T before=read<T>(&s.h,address);
    if(before==value)return true;
    EdenDsmodWriteOp op{};op.address=address;op.size=sizeof(T);op.expect=&before;op.value=&value;
    return s.writer.write_batch(s.writer.userdata,&op,1);
}
void helpers(State &s,uint64_t player) {
    auto *h=&s.h;auto energy=ptr(h,player+0x588);int maxEnergy=netInt(h,player,0x568);
    if(integer(h,h->main_base+0xc95c0f8)!=0){
        // These single-player helpers bypass the game's replicated setters.
        // Drop their pending work and restore any speed override in co-op.
        s.heal=s.freeze=s.infiniteEnergy=s.fastWalk=false;
        if(helperBusy(s))s.helperResult=-1;
        s.helperJobs.clear();s.helperRequests.clear();s.helperNext=0;
        s.packStage=0;s.packCall=s.friendCall=0;
    }
    if(s.heal){store<int32_t>(s,player+0x5fc,integer(h,player+0x600));if(energy)store<float>(s,energy+0x68,float(maxEnergy));s.heal=false;}
    if(s.infiniteEnergy&&energy&&read<float>(h,energy+0x68)<maxEnergy)store<float>(s,energy+0x68,float(maxEnergy));
    if(s.freeze)store<int32_t>(s,h->main_base+0xc95bea0,0);
    auto speed=ptr(h,player+0x68);
    if(s.fastWalk&&speed){if(s.speedField!=speed){s.speedField=speed;s.speedBase=integer(h,speed+0x68);}store<int32_t>(s,speed+0x68,s.speedBase+3);}
    else if(s.speedField){if(integer(h,s.speedField+0x68)==s.speedBase+3)store<int32_t>(s,s.speedField+0x68,s.speedBase);s.speedField=0;}
    publish(h,"stardew.helper.freeze",s.freeze);publish(h,"stardew.helper.energy",s.infiniteEnergy);publish(h,"stardew.helper.speed",s.fastWalk);
    if(s.helperPlayer&&s.helperPlayer!=player){s.helperJobs.clear();s.helperRequests.clear();s.packStage=0;s.packCall=0;s.helperNext=0;s.helperResult=-1;}
    while(s.helperNext<s.helperJobs.size()&&s.helperRequests.size()<8){
        auto id=h->queue_guest_call?h->queue_guest_call(h->userdata,&s.helperJobs[s.helperNext]):0;
        if(!id)break;if(s.maxFriends&&s.helperNext==0)s.friendCall=id;s.helperRequests.push_back(id);++s.helperNext;
    }
    publish(h,"stardew.helper.busy",helperBusy(s));publish(h,"stardew.helper.done",s.helperDone);
    publish(h,"stardew.helper.total",s.helperTotal);publish(h,"stardew.helper.result",s.helperResult);
}
bool menuPage(int page) {return page==10||page==12||page==13||(page>=14&&page<=17);}
void guestResults(State &s) {
    auto *h=&s.h;auto base=h->main_base;
    EdenDsmodGuestResult result{};result.struct_size=sizeof result;
    if(h->poll_guest_result)while(h->poll_guest_result(h->userdata,&result)){
        if(result.request_id==s.viewportCall){s.viewportCall=0;if(!result.flags&&h->log)h->log(h->userdata,EDEN_DSMOD_LOG_INFO,"Original viewport resize completed");}
        helperResult(s,result);
        if(result.request_id==s.menuCall)s.menuCall=0;
        if(result.flags&&h->log)h->log(h->userdata,EDEN_DSMOD_LOG_WARNING,"Guest companion call expired or was refused");
        if(result.request_id==s.removeCall){
            s.removeCall=0;
            if(s.removeStage==1&&!result.flags&&(result.integer&1)&&s.location==s.removeLocation&&s.furniture==s.removeFurniture){
                // This original handler consumes the collection's Guid, checks
                // inventory space, removes effects and transfers the same item.
                s.removeStage=2;s.removeCall=call(s,base+0x1503c50,{s.removeLocation,s.removeGuid[0],s.removeGuid[1]});
            }else s.removeStage=0;
        }
        if(result.request_id==s.previewCall){
            s.previewCall=0;s.placementValid=!result.flags&&(result.integer&1);
            if(s.commitPlacement&&s.placementValid&&s.furniture){
                auto player=ptr(h,base+0xc95bb50);
                if(s.furnitureSlot<0)s.placeCall=call(s,base+0x1a27020,{s.furniture,(uint64_t)s.previewX,(uint64_t)s.previewY,(uint64_t)netInt(h,s.furniture,0x228)});
                else s.placeCall=virtualCall(s,s.furniture,0x9f0,{s.location,(uint64_t)s.previewX*64,(uint64_t)s.previewY*64,player});
            }
            s.commitPlacement=false;
        }else if(result.request_id==s.placeCall){
            s.placeCall=0;
            if(s.furnitureSlot>=0&&!result.flags&&(result.integer&1)){
                auto count=netInt(h,s.furniture,0x98);if(count>1)store<int32_t>(s,ptr(h,s.furniture+0x98)+0x68,count-1);
                else call(s,base+0x13b8910,{ptr(h,base+0xc95bb50),s.furniture});
                s.furnitureSlot=-1;s.furniture=0;
            }
        }
    }
}
void menuSample(State &s,uint64_t menu,uint64_t type,int activeTab) {
    auto *h=&s.h;auto base=h->main_base;
    bool isGameMenu=type==base+stardew_inventory::gameMenuType;
    // A world dialogue owns its normal input until the player finishes it.
    if(type==base+stardew_inventory::dialogueType||chestMenu(h,menu,type))return;
    if(s.page==13&&!menu&&!helperBusy(s)&&s.helperResult!=0){s.page=0;s.menuFinished=true;s.ownedMenu=0;}
    if(menuPage(s.page)&&s.sawMenu&&!menu&&!s.menuSwitch){s.page=0;s.menuFinished=true;s.ownedMenu=0;}
    publish(h,"stardew.ui.finished",s.menuFinished);
    publish(h,"stardew.ui.active",menu!=0);publish(h,"stardew.ui.kind",isGameMenu?1:menu?2:0);
    publish(h,"stardew.ui.tab",activeTab);
    std::array<int,4> bounds{};
    if(menu)for(int i=0;i<4;i++)bounds[i]=integer(h,menu+0x28+i*4);
    for(int i=0;i<4;i++){char k[40];std::snprintf(k,sizeof k,"stardew.ui.%s",std::array<const char*,4>{"x","y","w","h"}[i]);publish(h,k,bounds[i]);}
    publish(h,"stardew.ui.viewportW",integer(h,base+0xc95bbd8));publish(h,"stardew.ui.viewportH",integer(h,base+0xc95bbdc));
    uint64_t now=h->get_tick(h->userdata);
    if(!menuPage(s.page)){
        if(s.ownedMenu&&s.ownedMenu==menu&&now-s.openedAt>=500){publish(h,"pdrv.b",1);s.openedAt=now;}
        if(!menu)s.ownedMenu=0;
        return;
    }
    if(menu&&s.menuSwitch){
        bool desired=s.page==13||isGameMenu;
        if(!desired){if(s.ownedMenu==menu&&now-s.openedAt>500){publish(h,"pdrv.b",1);s.openedAt=now;}return;}
        s.menuSwitch=false;s.sawMenu=true;
    }
    if(!menu){
        if(s.page==13)return;
        if(now-s.openedAt>1000){publish(h,"pdrv.x",1);s.openedAt=now;s.ownedMenu=UINT64_MAX;}
        return;
    }
    s.sawMenu=true;
    if(!s.ownedMenu||s.ownedMenu==UINT64_MAX)s.ownedMenu=menu;
    int tab=s.page==10||s.page==16?7:s.page==12?8:s.page==14?5:s.page==15?6:s.page==17?9:0;
    if(isGameMenu&&activeTab==tab)s.tabApplied=true;
    if(isGameMenu&&s.page!=13&&!s.tabApplied&&activeTab!=tab&&!s.menuCall)
        s.menuCall=call(s,base+0x1796d30,{menu,(uint64_t)tab,0});
    else if(isGameMenu&&s.page==10&&!s.achievementApplied&&activeTab==7&&!s.menuCall){
        auto pages=managedItems(h,ptr(h,menu+0x88),16);
        if(pages.size()>7&&integer(h,pages[7]+0x88)!=integer(h,base+0x98b56d4)){
            int region=integer(h,base+0x98b56ac);
            for(auto component:managedItems(h,ptr(h,pages[7]+0x58),2048))if(integer(h,component+0x48)==region){
                int x=integer(h,component+0x10)+integer(h,component+0x18)/2,y=integer(h,component+0x14)+integer(h,component+0x1c)/2;
                s.menuCall=virtualCall(s,menu,0x1b0,{(uint64_t)x,(uint64_t)y,0});s.achievementApplied=s.menuCall!=0;break;
            }
        }
    }
}
void previewSample(State &s,const stardew_inventory::Snapshot &bag,uint64_t menu,uint64_t type,int tab,int width,int height) {
    using namespace stardew_inventory;
    auto *h=&s.h;
    bool dialogue=type==h->main_base+dialogueType&&(s.menuHooks&Dialogue);
    bool fishing=type==h->main_base+fishingType&&(s.menuHooks&Fishing);
    bool chest=(s.menuHooks&Chest)&&chestMenu(h,menu,type);
    publish(h,"stardew.ui.dialogue",dialogue);
    publish(h,"stardew.ui.fishing",fishing);
    publish(h,"stardew.ui.chest",chest);
    int page=dialogue?dialoguePage:fishing?fishingPage:chest?chestPage:s.page;
    int requested=detachedTab(page);
    bool passive=detachedPage(page)&&!menu;
    bool native=menuPage(s.page)&&menu&&s.sawMenu&&!s.menuSwitch;
    bool gameMenu=type==h->main_base+gameMenuType,journal=type==h->main_base+journalType;
    bool canRoute=(gameMenu&&(s.menuHooks&GameMenu))||(journal&&(s.menuHooks&Journal));
    bool isolated=dialogue||fishing||chest||passive||(native&&canRoute&&(!gameMenu||s.tabApplied));
    int expectedTab=passive?requested:tab;
    bool matching=bag.serial&&bag.activeMenu==menu&&bag.tab==expectedTab&&
                  (!(passive||chest)||bag.page==page)&&bag.viewportW==width&&bag.viewportH==height;
    bool direct=!dialogue&&!fishing&&!chest&&((page==6&&!menu)||(native&&!canRoute));
    if(!(isolated&&matching)&&!direct){s.previewIdentity={};return;}
    uint64_t serial=isolated?bag.serial:0;
    if(isolated){
        constexpr const char *keys[]{"stardew.ui.x","stardew.ui.y","stardew.ui.w","stardew.ui.h"};
        for(int i=0;i<4;i++)publish(h,keys[i],bag.pageBounds[i]);
        publish(h,"stardew.ui.viewportW",width);publish(h,"stardew.ui.viewportH",height);
    }
    if(page==calendarPage)publishText(h,"stardew.calendar.detail",utf8(bag.calendarDetail));
    constexpr const char *cropKeys[]{"stardew.ui.crop.x","stardew.ui.crop.y","stardew.ui.crop.w","stardew.ui.crop.h"};
    for(int i=0;i<4;i++)publish(h,cropKeys[i],isolated?bag.crop[i]:0);
    if(dialogue){
        const auto& content=bag.dialogue;
        publishText(h,"stardew.dialogue.text",utf8(content.text));
        publishText(h,"stardew.dialogue.speaker",utf8(content.speaker));
        publish(h,"stardew.dialogue.count",content.choices.size());
        publish(h,"stardew.dialogue.selected",content.selected);
        publish(h,"stardew.dialogue.choicesReady",content.acceptsChoices);
        publish(h,"stardew.dialogue.expectsChoices",content.expectsChoices);
        publish(h,"stardew.dialogue.transitioning",content.transitioning);
        publish(h,"stardew.dialogue.canAdvance",content.canAdvance);
        constexpr const char *coordinates[]{"x","y","w","h"};
        char key[64];
        for(int i=0;i<4;i++){
            std::snprintf(key,sizeof key,"stardew.dialogue.portrait.%s",coordinates[i]);
            publish(h,key,content.portrait[i]);
        }
        for(size_t n=0;n<content.choices.size();n++){
            const auto& choice=content.choices[n];
            std::snprintf(key,sizeof key,"stardew.dialogue.choice.%zu.label",n);
            publishText(h,key,utf8(choice.label));
            for(int i=0;i<4;i++){
                std::snprintf(key,sizeof key,"stardew.dialogue.choice.%zu.%s",n,coordinates[i]);
                publish(h,key,choice.hit[i]);
            }
        }
    }
    std::array<uint64_t,8> identity{uint64_t(page),serial,menu,uint64_t(expectedTab),uint64_t(width),uint64_t(height),
                                    dialogue?bag.dialogue.token:0,dialogue?bag.dialogue.portraitID:
                                    isolated&&bag.atlas?bag.frames:0};
    if(identity!=s.previewIdentity){s.previewIdentity=identity;++s.previewRevision;}
    publish(h,"present.companion",serial);
    publish(h,"present.previewPage",page);
    publish(h,"present.previewRevision",s.previewRevision);
    publish(h,"stardew.ui.atlas",isolated&&bag.atlas);
}
void publishWorkbench(const EdenDsmodHostApi* h,const stardew_inventory::Snapshot& frame){
    using namespace stardew_inventory;
    if(!frame.atlas)return;
    char key[96];
    auto slots=[&](const char* group,const auto& names,int first){
        for(size_t n=0;n<names.size();n++){
            const auto& item=frame.items[first+n];
            if(!item.item)continue;
            std::snprintf(key,sizeof key,"stardew.%s.item.%zu.name",group,n);publishText(h,key,utf8(names[n]));
            if(first==0){
                std::snprintf(key,sizeof key,"stardew.bag.item.%zu.id",n);publishText(h,key,text(h,item.qualified));
            }
            std::snprintf(key,sizeof key,"stardew.%s.item.%zu.count",group,n);publish(h,key,item.count);
            std::snprintf(key,sizeof key,"stardew.%s.item.%zu.quality",group,n);publish(h,key,item.quality);
        }
    };
    slots("bag",frame.names,0);
    if(frame.page==0){
        const auto& feedback=frame.bagFeedback;
        publish(h,"stardew.bag.feedback.id",feedback.sequence);
        publish(h,"stardew.bag.feedback.action",int(feedback.action));
        publish(h,"stardew.bag.feedback.amount",feedback.amount);
        for(int n=0;n<bagSlotCount;n++){
            if(frame.mergeable[n]){
                std::snprintf(key,sizeof key,"stardew.bag.item.%d.mergeable",n);publish(h,key,1);
            }
            if(feedback.changed[n]){
                std::snprintf(key,sizeof key,"stardew.bag.feedback.%d",n);publish(h,key,1);
            }
        }
    }
    if(frame.page!=chestPage)return;
    slots("chest",frame.chestNames,bagSlotCount);
    const auto& feedback=frame.feedback;
    if(!feedback.sequence)return;
    publish(h,"stardew.chest.feedback.id",feedback.sequence);
    publish(h,"stardew.chest.feedback.action",int(feedback.action));
    publish(h,"stardew.chest.feedback.result",int(feedback.result));
    publish(h,"stardew.chest.feedback.count",feedback.moved.size());
    for(size_t n=0;n<feedback.moved.size();n++){
        std::snprintf(key,sizeof key,"stardew.chest.feedback.%zu.name",n);publishText(h,key,utf8(feedback.moved[n].first));
        std::snprintf(key,sizeof key,"stardew.chest.feedback.%zu.count",n);publish(h,key,feedback.moved[n].second);
    }
    for(size_t n=0;n<feedback.changed.size();n++)if(feedback.changed[n]){
        const bool box=n>=bagSlotCount;
        std::snprintf(key,sizeof key,"stardew.chest.feedback.%s.%zu",box?"chest":"bag",box?n-bagSlotCount:n);
        publish(h,key,1);
    }
}
void *create(const EdenDsmodHostApi *h,const char *) {
    auto *s=new State;s->h=*h;
    return s;
}
void destroy(void *p) {
    expandedRender=false;stardew_inventory::contextActive=false;stardew_inventory::mainMenuZoomEnabled=false;stardew_inventory::drawRequested=false;
    stardew_inventory::mainMenuTouchActive=false;stardew_inventory::chestFullView=false;stardew_inventory::touch({});
    stardew_world::enabled=false;stardew_world::tapRequest=1;
    stardew_world::toolTargetHook=false;
    stardew_world::pinch(stardew_world::ZoomCancel,1);
    if(mtl_companion_world_marker)mtl_companion_world_marker(0,0,0);
    if(mtl_companion_scaled_scene_enabled)mtl_companion_scaled_scene_enabled(0);
    if(mtl_companion_ui_insets_enabled)mtl_companion_ui_insets_enabled(0);
    if(mtl_companion_ui_fade)mtl_companion_ui_fade(0);
    delete static_cast<State *>(p);
}
void sample(void *p,const EdenDsmodHostApi *h) {
    auto &s=*static_cast<State *>(p);auto base=h->main_base;
    auto player=ptr(h,base+0xc95bb50);
    int mode=integer(h,base+0xc95c0d8),day=integer(h,base+0xc95beb0);
    bool ready=player && mode==3 && day>=1 && day<=28;
    publish(h,"stardew.ready",ready);publish(h,"stardew.mode",mode);
    publish(h,"stardew.multiplayer",ready&&integer(h,base+0xc95c0f8)!=0);
    publish(h,"stardew.multiplayer_mode",ready?integer(h,base+0xc95c0f8):0);
    publish(h,"stardew.day",day);publish(h,"stardew.year",integer(h,base+0xc95beb4));
    publish(h,"stardew.time",integer(h,base+0xc95beb8));
    publish(h,"stardew.season",integer(h,base+0xc95be28));
    publish(h,"stardew.rain",read<uint8_t>(h,base+0xc95be04)!=0);
    auto activeMenu=worldMenu(h);
    publish(h,"stardew.menu",activeMenu!=0);
    publish(h,"stardew.title",mode==0&&ptr(h,activeMenu)==base+0xc7d8148); // TitleMenu
    // The host drops old guest calls and their results on a presentation change.
    // A resize from that generation must not block the next viewport.
    int64_t generation=h->get_i64(h->userdata,"__presentation_generation",0);
    if(s.presentationGeneration!=generation){
        s.presentationGeneration=generation;
        s.viewportCall=0;
    }
    guestResults(s);
    bool visible=h->get_i64(h->userdata,"__aux_present",0)!=0;
    auto game=ptr(h,base+0xc95c228),screen=ptr(h,game+0xd0),ui=ptr(h,game+0xd8);
    auto serial=[&](uint64_t texture){auto native=ptr(h,texture+0x50);return read<uint32_t>(h,native+8)==0x584554?ptr(h,native+0x80):0;};
    auto scene=serial(screen),overlay=serial(ui);
    // The title and save menus also use Game1's targets. Require both native
    // textures before requesting a resize, even before a save is loaded.
    bool targets=game&&scene&&overlay;
    double aspect=h->get_i64(h->userdata,"__presentation_aspect",0)/65536.0;
    bool rendering=targets&&aspect>=.88888&&aspect<=3.5;
    if(mtl_companion_ui_insets_enabled)mtl_companion_ui_insets_enabled(ready&&rendering);
    if(mtl_companion_scaled_scene_enabled)mtl_companion_scaled_scene_enabled(rendering);
    // A resized window uses the original offscreen renderer at default zoom
    // too, bypassing the fixed 1920x1080 swapchain's final copy.
    // Only this verified vtable slot may change, with an expected-byte write.
    if(rendering&&!s.bufferHook&&ptr(h,base+0xc78b6d8)==base+0x1481530){
        originalBufferPredicate.store(base+0x1481530,std::memory_order_release);
        s.bufferHook=store<uint64_t>(s,base+0xc78b6d8,reinterpret_cast<uint64_t>(&renderOnBuffer));
        if(s.bufferHook)h->log(h->userdata,EDEN_DSMOD_LOG_INFO,"Expanded viewport uses original offscreen rendering");
    }
    // Loading and the first-day intro can draw before the companion is ready.
    // Clear and collect the fade for those frames as soon as the render targets exist.
    if((rendering||(ready&&visible))&&!s.inventoryHook&&ptr(h,base+0xc78b648)==base+0x14812c0){
        stardew_inventory::baseAddress.store(base,std::memory_order_release);
        stardew_inventory::originalDraw.store(base+0x14812c0,std::memory_order_release);
        s.inventoryHook=store<uint64_t>(s,base+0xc78b648,reinterpret_cast<uint64_t>(&stardew_inventory::draw));
        if(s.inventoryHook)h->log(h->userdata,EDEN_DSMOD_LOG_INFO,"Companion pages use the original game renderer");
    }
    if(rendering&&s.inventoryHook&&!s.fadeHook&&ptr(h,base+0xc78b778)==base+0x1486740)
        s.fadeHook=store<uint64_t>(s,base+0xc78b778,reinterpret_cast<uint64_t>(&drawScreenFade));
    if(ready&&rendering&&!s.worldHook&&ptr(h,base+0xc78b628)==base+0x14500a0){
        stardew_inventory::baseAddress.store(base,std::memory_order_release);
        stardew_world::originalUpdate.store(base+0x14500a0,std::memory_order_release);
        s.worldHook=store<uint64_t>(s,base+0xc78b628,reinterpret_cast<uint64_t>(&stardew_world::update));
        if(s.worldHook)h->log(h->userdata,EDEN_DSMOD_LOG_INFO,"Touch uses the original Stardew world update");
    }
    stardew_world::enabled.store(ready&&rendering&&s.worldHook,std::memory_order_release);
    if(ready&&rendering&&s.worldHook&&!s.toolHook&&ptr(h,base+0xc788e30)==base+0x1223aa0){
        s.toolHook=store<uint64_t>(s,base+0xc788e30,reinterpret_cast<uint64_t>(&stardew_world::targetToolLocation));
        stardew_world::toolTargetHook.store(s.toolHook,std::memory_order_release);
    }
    if(ready&&(visible||rendering)&&s.inventoryHook){
        for(auto &hook:stardew_inventory::hooks){
            if(!visible&&hook.flag!=stardew_inventory::GameMenu)continue;
            if(!(s.menuHooks&hook.flag)&&ptr(h,base+hook.slot)==base+hook.original&&
               store<uint64_t>(s,base+hook.slot,reinterpret_cast<uint64_t>(hook.function))){
                s.menuHooks|=hook.flag;
                char message[96];std::snprintf(message,sizeof message,"Original companion draw route %u enabled",hook.flag);
                h->log(h->userdata,EDEN_DSMOD_LOG_INFO,message);
            }
        }
    }
    auto menuType=ptr(h,activeMenu);
    bool gameMenu=menuType==base+stardew_inventory::gameMenuType;
    int activeTab=gameMenu?integer(h,activeMenu+0x68):-1;
    unsigned menuRoute=stardew_inventory::Dialogue|stardew_inventory::Fishing|stardew_inventory::Chest;
    if(ready&&visible&&activeMenu&&activeMenu==s.fishingHeldMenu&&
       menuType==base+stardew_inventory::fishingType)publish(h,"pdrv.y",1);
    else s.fishingHeldMenu=0;
    if(menuPage(s.page))menuRoute|=stardew_inventory::GameMenu;
    if(activeMenu&&s.ownedMenu==activeMenu)
        menuRoute|=gameMenu?stardew_inventory::GameMenu:stardew_inventory::Journal;
    stardew_inventory::routes.store(s.menuHooks&menuRoute,std::memory_order_release);
    stardew_inventory::requestedPage.store(s.page,std::memory_order_release);
    stardew_inventory::mainMenuZoomEnabled.store(ready&&rendering&&s.bufferHook&&
        (s.menuHooks&stardew_inventory::GameMenu),std::memory_order_release);
    stardew_inventory::contextActive.store(ready&&visible&&s.inventoryHook,std::memory_order_release);
    stardew_inventory::drawRequested.store(ready&&visible,std::memory_order_release);
    auto bag=stardew_inventory::snapshot();
    publish(h,"present.previewRevision",-1);
    publish(h,"stardew.bag.ready",bag.serial!=0);publish(h,"stardew.bag.frames",bag.frames);
    publish(h,"stardew.bag.viewportW",bag.viewportW);publish(h,"stardew.bag.viewportH",bag.viewportH);
    for(int i=0;i<4;i++){char k[64];std::snprintf(k,sizeof k,"stardew.bag.%s",std::array<const char*,4>{"x","y","w","h"}[i]);publish(h,k,bag.bounds[i]);}
    auto publishRects=[&](const char *group,const auto& rects){for(size_t n=0;n<rects.size();n++)for(int i=0;i<4;i++){char k[64];std::snprintf(k,sizeof k,"stardew.bag.%s.%zu.%s",group,n,std::array<const char*,4>{"x","y","w","h"}[i]);publish(h,k,rects[n][i]);}};
    publishRects("tab",bag.tabs);publishRects("slot",bag.slots);publishRects("equipment",bag.equipment);publishRects("button",bag.buttons);
    if(bag.page==stardew_inventory::chestPage){
        publish(h,"stardew.chest.slots",bag.chestCapacity);
        for(int n=0;n<bag.chestCapacity;n++)for(int i=0;i<4;i++){
            char key[64];std::snprintf(key,sizeof key,"stardew.chest.slot.%d.%s",n,std::array<const char*,4>{"x","y","w","h"}[i]);
            publish(h,key,bag.chestSlots[n][i]);
        }
        for(int i=0;i<4;i++){
            char key[64];std::snprintf(key,sizeof key,"stardew.chest.fill.%s",std::array<const char*,4>{"x","y","w","h"}[i]);
            publish(h,key,bag.buttons[0][i]);
        }
    }
    publishWorkbench(h,bag);
    if(s.page==stardew_inventory::mapPage&&bag.page==s.page&&!activeMenu){
        publish(h,"stardew.map.located",bag.mapLocated);
        publish(h,"stardew.map.x",bag.mapPoint[0]);
        publish(h,"stardew.map.y",bag.mapPoint[1]);
        publishText(h,"stardew.map.location",utf8(bag.locationName));
    }
    if(stardew_inventory::notebookPage(s.page)&&bag.page==s.page&&!activeMenu){
        publish(h,"stardew.notebook.ready",1);
        publish(h,"stardew.notebook.count",bag.notes.size());
        for(size_t n=0;n<bag.notes.size();n++){
            const auto& row=bag.notes[n];
            char key[80];
            std::snprintf(key,sizeof key,"stardew.notebook.%zu.name",n);publishText(h,key,utf8(row.name));
            std::snprintf(key,sizeof key,"stardew.notebook.%zu.detail",n);publishText(h,key,utf8(row.detail));
            std::snprintf(key,sizeof key,"stardew.notebook.%zu.level",n);publish(h,key,row.level);
            std::snprintf(key,sizeof key,"stardew.notebook.%zu.kind",n);publish(h,key,row.kind);
            if(s.page==stardew_inventory::calendarPage){
                constexpr const char* fields[]{"x","y","w","h"};
                for(int axis=0;axis<4;axis++){
                    std::snprintf(key,sizeof key,"stardew.notebook.%zu.%s",n,fields[axis]);publish(h,key,row.hit[axis]);
                }
            }else if(stardew_inventory::journalPage(s.page)){
                std::snprintf(key,sizeof key,"stardew.notebook.%zu.objective",n);publishText(h,key,utf8(row.objective));
            }else if(s.page==stardew_inventory::socialPage&&row.kind){
                std::snprintf(key,sizeof key,"stardew.notebook.%zu.sprite",n);publishText(h,key,utf8(row.sprite));
                std::snprintf(key,sizeof key,"stardew.notebook.%zu.gifts",n);publish(h,key,row.gifts);
                std::snprintf(key,sizeof key,"stardew.notebook.%zu.talked",n);publish(h,key,row.talked);
                std::snprintf(key,sizeof key,"stardew.notebook.%zu.lockedHearts",n);publish(h,key,row.lockedHearts);
            }
        }
    }
    if(s.page==stardew_inventory::quickCraftPage&&bag.page==s.page&&!activeMenu){
        publish(h,"stardew.craft.frame",bag.frames);
        publish(h,"stardew.craft.count",bag.recipes.size());
        publish(h,"stardew.craft.result",bag.craftResult);
        publish(h,"stardew.craft.selected",bag.craftedIndex);
        for(size_t n=0;n<bag.recipes.size();n++){
            const auto& recipe=bag.recipes[n];
            char key[96];
            std::snprintf(key,sizeof key,"stardew.craft.%zu.name",n);publishText(h,key,utf8(recipe.name));
            std::snprintf(key,sizeof key,"stardew.craft.%zu.ready",n);publish(h,key,recipe.ready);
            std::snprintf(key,sizeof key,"stardew.craft.%zu.count",n);publish(h,key,recipe.ingredients.size());
            for(size_t j=0;j<recipe.ingredients.size();j++){
                const auto& ingredient=recipe.ingredients[j];
                std::snprintf(key,sizeof key,"stardew.craft.%zu.%zu.name",n,j);publishText(h,key,utf8(ingredient.name));
                std::snprintf(key,sizeof key,"stardew.craft.%zu.%zu.have",n,j);publish(h,key,ingredient.have);
                std::snprintf(key,sizeof key,"stardew.craft.%zu.%zu.need",n,j);publish(h,key,ingredient.need);
            }
        }
    }
    rendering=rendering&&s.bufferHook;
    expandedRender.store(rendering,std::memory_order_release);
    int width=1920,height=1080;
    if(rendering){
        // Preserve the base pixel scale and let the native UI lay out again.
        if(aspect>=16.0/9.0)width=std::lround(height*aspect);
        else height=std::lround(width/aspect);
    }
    auto options=ptr(h,game+0x90);
    float worldScale=1,uiScale=1;
    if(ptr(h,options)==base+0xc811818){
        float deviceScale=read<float>(h,game+0x54);
        float world=read<float>(h,options+0x58),interface=read<float>(h,options+0x6c)*deviceScale;
        if(!read<uint8_t>(h,game+0xeb))world*=deviceScale;
        if(std::isfinite(world)&&world>=.45f&&world<=3.f)worldScale=world;
        if(std::isfinite(interface)&&interface>=.45f&&interface<=3.f)uiScale=interface;
    }
    auto matching=[&](uint64_t texture,float scale){
        return std::abs(integer(h,texture+0x58)-int(std::lround(width/scale)))<=1&&
               std::abs(integer(h,texture+0x5c)-int(std::lround(height/scale)))<=1;
    };
    bool pending=targets&&(!matching(screen,worldScale)||!matching(ui,uiScale));
    if(pending&&!s.viewportCall)s.viewportCall=virtualCall(s,game,0xc0,{(uint64_t)width,(uint64_t)height});
    publish(h,"present.pending",pending||s.viewportCall);
    if(targets&&s.lastScene!=scene){s.lastScene=scene;char message[160];std::snprintf(message,sizeof message,"Scene targets %llu/%llu at %dx%d",(unsigned long long)scene,(unsigned long long)overlay,integer(h,screen+0x58),integer(h,screen+0x5c));h->log(h->userdata,EDEN_DSMOD_LOG_INFO,message);}
    publish(h,"present.scene",rendering&&!pending&&!s.viewportCall?scene:0);
    publish(h,"present.overlay",rendering&&!pending&&!s.viewportCall?overlay:0);
    publish(h,"present.flipY",1);
    if(!ready||!visible){s.previewIdentity={};s.todayLocation=0;return;}
    helpers(s,player);
    menuSample(s,activeMenu,menuType,activeTab);
    previewSample(s,bag,activeMenu,menuType,activeTab,integer(h,ui+0x58),integer(h,ui+0x5c));
    if(s.page==0||s.page==stardew_inventory::todayPage)
        todaySample(s,ptr(h,game+0x30),s.page==stardew_inventory::todayPage);
    if(s.page==6)furnitureSample(s,player);
    publishText(h,"stardew.name",netText(h,player,0xa8));
    publishText(h,"stardew.farm",netText(h,player,0x2d0));
    int health=integer(h,player+0x5fc),maxHealth=integer(h,player+0x600);
    publish(h,"stardew.health",std::clamp(health,0,10000));
    publish(h,"stardew.maxHealth",std::clamp(maxHealth,1,10000));
    auto energyField=ptr(h,player+0x588);
    float energy=energyField ? read<float>(h,energyField+0x68):0;
    publish(h,"stardew.energy",std::isfinite(energy)?int(energy):0);
    publish(h,"stardew.maxEnergy",std::clamp(netInt(h,player,0x568),1,10000));
    static const unsigned skillOffsets[]={0x538,0x540,0x550,0x558,0x548};
    for(unsigned i=0;i<5;i++){char k[64];std::snprintf(k,sizeof k,"stardew.skill.%u",i);publish(h,k,std::clamp(netInt(h,player,skillOffsets[i]),0,100));}
    int maxItems=netInt(h,player,0x570),selected=netInt(h,player,0x4e0);
    if(maxItems<12 || maxItems>36 || maxItems%12)return;
    auto inventoryRef=ptr(h,player+0x1e0);
    auto inventory=inventoryRef ? ptr(h,inventoryRef+0x68):0;
    auto list=inventory ? ptr(h,inventory+0x10):0;
    int count=list ? netInt(h,list,0x50):0;
    if(count<0 || count>36)return;
    auto refs=list ? ptr(h,list+0x58):0;
    auto root=refs ? ptr(h,refs+0x68):0;
    auto managedList=root ? ptr(h,root+0x58):0;
    int capacity=managedList ? integer(h,managedList+0x18):0;
    auto array=managedList ? ptr(h,managedList+0x10):0;
    auto data=array ? ptr(h,array+0x10):0;
    std::array<uint64_t,36> items{};
    if(count && (capacity<count || capacity>4096 || !data || !h->read_memory(h->userdata,data,items.data(),count*8)))return;
    publish(h,"stardew.slots",maxItems);publish(h,"stardew.selected",selected);
    for(int i=0;i<maxItems;i++) {
        auto item=i<count && items[i] ? ptr(h,items[i]+0x68):0;
        char key[80];auto slot=[&](const char *name,int64_t value){std::snprintf(key,sizeof key,"stardew.item.%d.%s",i,name);publish(h,key,value);};
        slot("present",item!=0);
        if(!item)continue;
        auto id=netText(h,item,0x70),name=netText(h,item,0x60);
        auto qualified=text(h,ptr(h,item+0x78));
        bool weapon=qualified.rfind("(W)",0)==0 || name=="Scythe" || name=="Golden Scythe" || name=="Iridium Scythe";
        bool tool=weapon || qualified.rfind("(T)",0)==0 || id=="Axe" || id=="Hoe" || id=="Pickaxe" || id=="WateringCan" || id=="FishingRod" || id=="Pan" || id=="ReturnScepter";
        std::snprintf(key,sizeof key,"stardew.item.%d.id",i);publishText(h,key,id);
        std::snprintf(key,sizeof key,"stardew.item.%d.name",i);publishText(h,key,name);
        int icon=tool ? netInt(h,item,0xb0):netInt(h,item,0x68);
        if(icon<0 && !id.empty() && std::all_of(id.begin(),id.end(),[](char c){return c>='0' && c<='9';}))icon=std::atoi(id.c_str());
        slot("kind",qualified.rfind("(F)",0)==0?3:weapon?2:tool?1:0);slot("index",icon);slot("count",std::clamp(netInt(h,item,0x98),0,9999));
        slot("quality",netInt(h,item,0x90));
    }
}
EdenDsmodBool action(void *p,const char *name,int64_t value) {
    auto &s=*static_cast<State *>(p);
#if TARGET_OS_SIMULATOR
    // Exercise the same native gesture paths in isolated simulator runs.
    if(std::getenv("DM_COMPANION_TRACE")){
        if(!std::strcmp(name,"test.world_zoom")&&value>=500&&value<=2000){
            stardew_world::zoomReplay.store(int(value));return true;
        }
        if(!std::strcmp(name,"test.world_tap")&&value>=0&&value<=UINT32_MAX){
            dm_stardew_world_tap(uint16_t(value),uint16_t(value>>16));return true;
        }
    }
#endif
    if(!std::strcmp(name,"ui_open"))return true;
    if(!std::strcmp(name,"bag_cancel")){
        stardew_world::tapRequest.store(1,std::memory_order_release);
        stardew_world::pinch(stardew_world::ZoomCancel,1);
        stardew_inventory::touch({});
        stardew_inventory::chestFullView=false;
        s.fishingHeldMenu=0;
        s.menuCall=s.previewCall=s.placeCall=s.removeCall=s.viewportCall=0;s.removeStage=0;s.commitPlacement=false;
        if(helperBusy(s))s.helperResult=-1;s.helperJobs.clear();s.helperRequests.clear();s.helperNext=0;s.packStage=0;s.packCall=0;s.friendCall=0;return true;
    }
    if(!std::strcmp(name,"stardew_chest_full")){
        stardew_inventory::chestFullView.store(value!=0,std::memory_order_release);
        return true;
    }
    if(!std::strcmp(name,"fishing_release")){s.fishingHeldMenu=0;return true;}
    if(!std::strcmp(name,"fishing_hold")){
        auto menu=worldMenu(&s.h);
        if(!menu||ptr(&s.h,menu)!=s.h.main_base+stardew_inventory::fishingType||
           s.previewIdentity[0]!=stardew_inventory::fishingPage||s.previewIdentity[2]!=menu||
           value!=s.previewRevision)return false;
        s.fishingHeldMenu=menu;
        return true;
    }
    if(!std::strcmp(name,"stardew_page")&&value>=0&&
       (value<=19||value==stardew_inventory::todayPage||value==stardew_inventory::quickCraftPage)){
        stardew_inventory::touch({});s.page=int(value);if(value==13)s.helperResult=0;
        s.menuCall=0;s.openedAt=0;s.menuSwitch=true;s.sawMenu=false;s.menuFinished=false;
        s.commitPlacement=false;s.tabApplied=s.achievementApplied=false;return true;
    }
    if(!std::strcmp(name,"stardew_craft_one")){
        if(s.page!=stardew_inventory::quickCraftPage||worldMenu(&s.h))return false;
        auto book=stardew_inventory::snapshot();
        uint32_t revision=uint64_t(value)>>32,index=uint32_t(value);
        if(book.page!=s.page||revision!=uint32_t(book.frames)||index>=book.recipes.size())return false;
        stardew_inventory::Touch request;
        request.serial=book.frames;request.slot=0x1b0;request.recipeIndex=int(index);
        return stardew_inventory::touch(request);
    }
    if(!std::strncmp(name,"stardew_bag_",12)){
        using stardew_inventory::BagAction;
        const auto action=!std::strcmp(name,"stardew_bag_split")?BagAction::Split:
                          !std::strcmp(name,"stardew_bag_merge")?BagAction::Merge:
                          !std::strcmp(name,"stardew_bag_organize")?BagAction::Organize:
                          !std::strcmp(name,"stardew_bag_equip")?BagAction::Equip:
                          !std::strcmp(name,"stardew_bag_move")?BagAction::Move:BagAction::None;
        const uint64_t token=uint64_t(value);
        const uint32_t from=uint16_t(token),to=uint16_t(token>>16);
        if(action==BagAction::None||s.page!=0||s.previewIdentity[0]!=0||
           !s.previewIdentity[1]||!s.previewIdentity[7]||worldMenu(&s.h)||
           uint32_t(token>>32)!=uint32_t(s.previewRevision)||from>=36||
           (action==BagAction::Move?(to>=36||to==from):to!=0))return false;
        stardew_inventory::Touch request;
        request.serial=s.previewIdentity[1];request.slot=0x1b0;
        request.bagAction=action;request.bagIndex=from;request.contentFrame=s.previewIdentity[7];
        if(action==BagAction::Move)request.bagDestination=to;
        return stardew_inventory::touch(request);
    }
    if(!std::strncmp(name,"helper_",7)&&integer(&s.h,s.h.main_base+0xc95c0f8)!=0)return false;
    if(!std::strcmp(name,"helper_heal")){s.heal=true;return true;}
    if(!std::strcmp(name,"helper_freeze")){s.freeze=value!=0;return true;}
    if(!std::strcmp(name,"helper_energy")){s.infiniteEnergy=value!=0;return true;}
    if(!std::strcmp(name,"helper_speed")){s.fastWalk=value!=0;return true;}
    if(!std::strcmp(name,"helper_money")){auto player=ptr(&s.h,s.h.main_base+0xc95bb50);return player&&call(s,s.h.main_base+0x13b9aa0,{player,10000})!=0;}
    if(!std::strncmp(name,"helper_",7))return startHelper(s,name);
    if(!std::strncmp(name,"furniture_",10)){
        auto *h=&s.h;if(s.page!=6||worldMenu(h)||integer(h,h->main_base+0xc95c0f8)!=0)return false;
        if(!std::strcmp(name,"furniture_select")&&value>=0&&size_t(value)<s.furnitureList.size()){
            s.furniture=s.furnitureList[value];s.furnitureSlot=-1;s.placementValid=true;s.previewCall=0;s.commitPlacement=false;
            auto position=ptr(h,s.furniture+0xa0);s.previewX=int(read<float>(h,position+0x68));s.previewY=int(read<float>(h,position+0x6c));return true;
        }
        if(!std::strcmp(name,"furniture_inventory")&&value>=0&&value<36){
            auto player=ptr(h,h->main_base+0xc95bb50),inventory=ptr(h,ptr(h,player+0x1e0)+0x68);
            auto items=netItems(h,ptr(h,inventory+0x10),36);
            if(size_t(value)>=items.size()||text(h,ptr(h,items[value]+0x78)).rfind("(F)",0)!=0)return false;
            s.furniture=items[value];s.furnitureSlot=int(value);s.placementValid=false;return true;
        }
        if(!s.furniture)return false;
        if(!std::strcmp(name,"furniture_rotate")){s.placementValid=false;return virtualCall(s,s.furniture,0xba0)!=0;}
        if(!std::strcmp(name,"furniture_remove")&&s.furnitureSlot<0){
            if(s.removeCall)return false;
            auto found=std::find(s.furnitureList.begin(),s.furnitureList.end(),s.furniture);if(found==s.furnitureList.end())return false;
            size_t index=found-s.furnitureList.begin();auto collection=ptr(h,s.location+0x2a8),ids=ptr(h,collection+0x50);
            if(integer(h,ids+0x18)!=int(s.furnitureList.size()))return false;
            auto data=ptr(h,ptr(h,ids+0x10)+0x10);
            if(!h->read_memory(h->userdata,data+index*16,s.removeGuid,16))return false;
            s.removeLocation=s.location;s.removeFurniture=s.furniture;s.removeStage=1;
            return (s.removeCall=virtualCall(s,s.furniture,0xa80))!=0;
        }
        if(!std::strcmp(name,"furniture_preview")||!std::strcmp(name,"furniture_place")){
            int x=uint64_t(value)&65535,y=(uint64_t(value)>>16)&65535;if(x>512||y>512)return false;
            s.commitPlacement=!std::strcmp(name,"furniture_place");return previewFurniture(s,x,y)!=0;
        }
        return false;
    }
    if(!std::strcmp(name,"dialogue_continue")||!std::strcmp(name,"dialogue_answer")){
        auto menu=worldMenu(&s.h);
        uint64_t packed=uint64_t(value);
        unsigned x=uint16_t(packed),y=uint16_t(packed>>16);
        if(!menu||ptr(&s.h,menu)!=s.h.main_base+stardew_inventory::dialogueType||
           s.previewIdentity[0]!=stardew_inventory::dialoguePage||s.previewIdentity[2]!=menu||
           !s.previewIdentity[1]||!s.previewIdentity[6]||uint32_t(packed>>32)!=uint32_t(s.previewRevision)||
           x>=8192||y>=8192)return false;
        bool question=read<uint8_t>(&s.h,menu+0xde);
        if(question!=!std::strcmp(name,"dialogue_answer"))return false;
        return stardew_inventory::touch({menu,s.previewIdentity[1],0x1b0,int(x),int(y),s.previewIdentity[6]});
    }
    if(!std::strncmp(name,"menu_",5)){
        uint64_t packed=uint64_t(value);
        unsigned x=packed&65535,y=(packed>>16)&65535;
        if(x>=8192||y>=8192)return false;
        auto menu=worldMenu(&s.h);
        if(uint32_t(packed>>32)!=uint32_t(s.previewRevision)||s.previewIdentity[2]!=menu)return false;
        int scroll=!std::strcmp(name,"menu_scroll_up")?120:!std::strcmp(name,"menu_scroll_down")?-120:0;
        if(scroll){
            if(menu||s.page!=stardew_inventory::socialPage||s.previewIdentity[0]!=uint64_t(s.page))return false;
            return stardew_inventory::touch({0,s.previewIdentity[1],0x210,int(x),int(y),0,scroll});
        }
        using stardew_inventory::StackSplit;
        StackSplit split=StackSplit::None;
        if(!std::strcmp(name,"menu_split_one"))split=StackSplit::One;
        if(!std::strcmp(name,"menu_split_half"))split=StackSplit::Half;
        if(split!=StackSplit::None&&(menu||(s.page!=8&&!(s.page==0&&split==StackSplit::Half))))return false;
        unsigned slot=!std::strcmp(name,"menu_right")?0x1d0:!std::strcmp(name,"menu_drag")?0x1a0:!std::strcmp(name,"menu_up")?0x190:0x1b0;
        if(s.previewIdentity[0]==stardew_inventory::dialoguePage)return false;
        using stardew_inventory::ChestAction;
        ChestAction transfer=ChestAction::None;
        if(!std::strcmp(name,"menu_store"))transfer=ChestAction::Store;
        if(!std::strcmp(name,"menu_take"))transfer=ChestAction::Take;
        if(!std::strcmp(name,"menu_fill"))transfer=ChestAction::Fill;
        if(!std::strcmp(name,"menu_organize_chest"))transfer=ChestAction::Organize;
        if(s.previewIdentity[0]==stardew_inventory::chestPage&&chestMenu(&s.h,menu,ptr(&s.h,menu))){
            if(transfer!=ChestAction::None&&!s.previewIdentity[7])return false;
            stardew_inventory::Touch request{menu,s.previewIdentity[1],slot,int(x),int(y),0,0,split,transfer};
            request.contentFrame=s.previewIdentity[7];
            return stardew_inventory::touch(request);
        }
        if(transfer!=ChestAction::None)return false;
        if(s.previewIdentity[0]!=uint64_t(s.page))return false;
        if(!menu&&stardew_inventory::detachedPage(s.page)&&s.previewIdentity[1])
            return stardew_inventory::touch({0,s.previewIdentity[1],slot,int(x),int(y),0,0,split});
        if(!menu||!menuPage(s.page))return false;
        return virtualCall(s,menu,slot,{x,y,1})!=0;
    }
    return false;
}
EdenDsmodBool loadImage(void *instance,const EdenDsmodHostApi *h,const char *key,void *receiver,EdenDsmodImageSink sink) {
    stardew_art::Texture image;
    constexpr char textPrefix[]="module:stardew/text/";
    constexpr char blockPrefix[]="module:stardew/block/";
    constexpr char villagerPrefix[]="module:stardew/villager/";
    if(!std::strncmp(key,villagerPrefix,sizeof villagerPrefix-1)){
        std::string name=key+sizeof villagerPrefix-1;
        if(name.empty()||name.size()>48||!std::all_of(name.begin(),name.end(),[](unsigned char c){
            return (c>='A'&&c<='Z')||(c>='a'&&c<='z')||(c>='0'&&c<='9')||c==' '||c=='_'||c=='-';
        }))return false;
        if(!stardew_art::texture(h,("Content/Characters/"+name+".xnb").c_str(),image))return false;
    }else if(!std::strncmp(key,textPrefix,sizeof textPrefix-1)) {
        if(!static_cast<State*>(instance)->text.draw(h,key+sizeof textPrefix-1,image))return false;
    } else if(!std::strncmp(key,blockPrefix,sizeof blockPrefix-1)) {
        const char *width=key+sizeof blockPrefix-1;
        char *body;
        long wrap=std::strtol(width,&body,10);
        if(body==width||*body!='/'||wrap<64||wrap>2048)return false;
        if(!static_cast<State*>(instance)->text.draw(h,body+1,image,int(wrap)))return false;
    } else {
        const char *file=nullptr;
        if(!std::strcmp(key,"module:stardew/map"))file="Content/LooseSprites/map.xnb";
        else if(!std::strcmp(key,"module:stardew/map-winter"))file="Content/LooseSprites/map_winter.xnb";
        else if(!std::strcmp(key,"module:stardew/tools"))file="Content/TileSheets/tools.xnb";
        else if(!std::strcmp(key,"module:stardew/objects"))file="Content/Maps/springobjects.xnb";
        else if(!std::strcmp(key,"module:stardew/weapons"))file="Content/TileSheets/weapons.xnb";
        else if(!std::strcmp(key,"module:stardew/menu"))file="Content/Maps/MenuTiles.xnb";
        else if(!std::strcmp(key,"module:stardew/cursors"))file="Content/LooseSprites/Cursors.xnb";
        else if(!std::strcmp(key,"module:stardew/cursors16"))file="Content/LooseSprites/Cursors_1_6.xnb";
        else if(!std::strcmp(key,"module:stardew/daybg"))file="Content/LooseSprites/daybg.xnb";
        else if(!std::strcmp(key,"module:stardew/nightbg"))file="Content/LooseSprites/nightbg.xnb";
        else if(!std::strcmp(key,"module:stardew/furniture"))file="Content/TileSheets/furniture.xnb";
        else return false;
        if(!stardew_art::texture(h,file,image))return false;
    }
    sink(receiver,image.w,image.h,image.pixels.data(),image.pixels.size());return true;
}
void configureWrite(void *p,const EdenDsmodHostWriteApi *h) {static_cast<State*>(p)->writer=*h;}
const EdenDsmodModuleWriteExtensions writeExtensions={EDEN_DSMOD_WRITE_EXT_VERSION,sizeof(EdenDsmodModuleWriteExtensions),EDEN_DSMOD_WRITE_EXT_HASH,configureWrite};
const EdenDsmodModuleApi api={EDEN_DSMOD_MODULE_ABI_VERSION,sizeof(EdenDsmodModuleApi),0,EDEN_DSMOD_MODULE_ABI_HASH,UINT64_C(0x0100E65002BB8000),"Stardew Duo",EDEN_DSMOD_CAP_ROMFS_READ|EDEN_DSMOD_CAP_EXTENSIONS|EDEN_DSMOD_CAP_GUEST_CALL,supports,create,destroy,sample,nullptr};
const EdenDsmodModuleExtensions extensions={EDEN_DSMOD_EXT_VERSION,sizeof(EdenDsmodModuleExtensions),EDEN_DSMOD_EXT_HASH,nullptr,action,loadImage};
}
static void requestWorldTouch(uint16_t x,uint16_t y,uint64_t intent){
    if(stardew_world::enabled.load(std::memory_order_acquire)&&!stardew_world::manualMove.load(std::memory_order_acquire))
        stardew_world::tapRequest.store((UINT64_C(1)<<63)|intent|uint64_t(x)|(uint64_t(y)<<16),std::memory_order_release);
}
extern "C" int dm_stardew_main_menu_touch_active() {
    return stardew_inventory::mainMenuTouchActive.load(std::memory_order_acquire);
}
extern "C" void dm_stardew_world_tap(uint16_t x,uint16_t y) {requestWorldTouch(x,y,0);}
extern "C" void dm_stardew_world_till(uint16_t x,uint16_t y) {requestWorldTouch(x,y,stardew_world::tillRequest);}
extern "C" void dm_stardew_stop_walk(void) {
    stardew_world::tapRequest.store(1,std::memory_order_release);
}
extern "C" void dm_stardew_manual_walk_input(int active) {
    stardew_world::manualMove.store(active!=0,std::memory_order_release);
    if(active)dm_stardew_stop_walk();
}
extern "C" void dm_stardew_camera_gesture(int phase,double scale) {
    using namespace stardew_world;
    if(phase<ZoomBegin||phase>ZoomCancel||(!enabled.load(std::memory_order_acquire)&&phase!=ZoomCancel))return;
    pinch(phase,scale);
}
extern "C" const EdenDsmodModuleApi *eden_dsmod_get_module(uint32_t v,uint64_t hash) {return v==EDEN_DSMOD_MODULE_ABI_VERSION && hash==EDEN_DSMOD_MODULE_ABI_HASH ? &api:nullptr;}
extern "C" const EdenDsmodModuleExtensions *eden_dsmod_get_extensions(uint32_t v,uint64_t hash) {return v==EDEN_DSMOD_EXT_VERSION && hash==EDEN_DSMOD_EXT_HASH ? &extensions:nullptr;}
extern "C" const EdenDsmodModuleWriteExtensions *eden_dsmod_get_write_extensions(uint32_t v,uint64_t hash) {return v==EDEN_DSMOD_WRITE_EXT_VERSION&&hash==EDEN_DSMOD_WRITE_EXT_HASH?&writeExtensions:nullptr;}
