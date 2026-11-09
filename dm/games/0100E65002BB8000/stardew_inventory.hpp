// SPDX-License-Identifier: GPL-3.0-or-later
// Draw the verified game's companion pages on its own render thread.
#pragma once
#include <chrono>
#include <mutex>

extern "C" int mtl_companion_ui_point(uint32_t width,uint32_t height,double u,double v,double *x,double *y)
    __attribute__((weak_import));
extern "C" void mtl_companion_ui_fade(float opacity) __attribute__((weak_import));

namespace stardew_inventory {
enum MenuRoute : unsigned { Dialogue=1, GameMenu=2, Journal=4, Calendar=8, Fishing=16, Chest=32 };
constexpr uint64_t dialogueType=0xc7c9a28,gameMenuType=0xc7cc2e0,journalType=0xc7d42d8,mapType=0xc7cff00;
constexpr uint64_t fishingType=0xc7c4d40;
constexpr uint64_t itemGrabType=0xc7cdca0;
constexpr uint64_t skillsType=0xc7d5db0;
constexpr uint64_t inventoryType=0xc7cd530,craftingType=0xc7c93c8;
constexpr uint64_t collectionsType=0xc7c7e10;
constexpr uint64_t activeMenuField=0xc95c140;
constexpr int dialoguePage=20;
constexpr int fishingPage=21;
constexpr int chestPage=22, todayPage=23, quickCraftPage=24;
constexpr int mapPage=1, calendarPage=3, socialPage=4;
constexpr int mapPortraitSize=80;
constexpr int atlasColumns=12, atlasCell=64, bagSlotCount=36, chestSlotLimit=72;
constexpr unsigned itemGrabSource=0x130, shippingBin=0xdf;
constexpr int chestSource=1;
static bool journalPage(int page){return page==7||page==11;}
static bool notebookPage(int page){return page==calendarPage||page==socialPage||journalPage(page);}
static int detachedTab(int page) {
    switch(page){
        case 0:return 0;
        case 8:return 0;
        case socialPage:return 2;
        case 5:return 4;
        case 18:return 1;
        case 19:return 3;
        default:return -1;
    }
}
static bool detachedPage(int page){return detachedTab(page)>=0||journalPage(page)||page==mapPage||page==calendarPage;}
struct DialogueChoice {
    std::u16string label;
    std::array<int,4> hit{};
};
struct DialogueContent {
    std::u16string text,speaker;
    std::vector<DialogueChoice> choices;
    std::array<int,4> portrait{};
    uint64_t token=0,portraitID=0;
    int selected=-1;
    bool acceptsChoices=false,expectsChoices=false,transitioning=false,canAdvance=false;
};
struct WorkbenchItem {
    uint64_t item=0,qualified=0;
    int count=0,quality=0,graphic=0;
    bool operator==(const WorkbenchItem& other) const {
        return item==other.item&&qualified==other.qualified&&count==other.count&&
               quality==other.quality&&graphic==other.graphic;
    }
};
using WorkbenchItems=std::array<WorkbenchItem,bagSlotCount+chestSlotLimit>;
enum class BagAction { None, Split, Merge, Organize, Equip, Move };
struct BagFeedback {
    uint64_t sequence=0;
    BagAction action=BagAction::None;
    int amount=0;
    std::array<bool,bagSlotCount> changed{};
};
enum class ChestAction { None, Store, Take, Fill, Organize };
enum class ChestResult { Moved, Unchanged, Full };
struct ChestFeedback {
    uint64_t sequence=0;
    ChestAction action=ChestAction::None;
    ChestResult result=ChestResult::Unchanged;
    std::array<bool,bagSlotCount+chestSlotLimit> changed{};
    std::vector<std::pair<std::u16string,int>> moved;
};
struct RecipeIngredient {
    std::u16string name;
    int have=0,need=0;
};
struct WorkbenchRecipe {
    uint64_t recipe=0;
    int page=0,x=0,y=0;
    bool ready=false;
    std::u16string name;
    std::vector<RecipeIngredient> ingredients;
};
struct NotebookRow {
    std::u16string name,detail,sprite,objective;
    int level=0,kind=0,gifts=0;
    bool talked=false,lockedHearts=false;
    std::array<int,4> hit{};
};
struct Snapshot {
    uint64_t serial=0,frames=0;
    uint64_t activeMenu=0;
    int page=-1,tab=-1;
    MenuRoute route{};
    int viewportW=0,viewportH=0;
    bool atlas=false;
    std::array<int,4> bounds{};
    std::array<int,4> pageBounds{};
    std::array<int,4> crop{};
    std::array<std::array<int,4>,10> tabs{};
    std::array<std::array<int,4>,36> slots{};
    std::array<std::array<int,4>,72> chestSlots{};
    int chestCapacity=0;
    std::array<std::u16string,36> names{};
    std::array<std::u16string,chestSlotLimit> chestNames{};
    WorkbenchItems items{};
    BagFeedback bagFeedback;
    std::array<bool,bagSlotCount> mergeable{};
    ChestFeedback feedback;
    std::vector<WorkbenchRecipe> recipes;
    std::vector<NotebookRow> notes;
    std::u16string locationName;
    std::array<int,2> mapPoint{};
    bool mapLocated=false;
    int craftResult=0,craftedIndex=-1;
    std::array<std::array<int,4>,6> equipment{};
    std::array<std::array<int,4>,3> buttons{}; // organize, trash, close
    std::u16string calendarDetail;
    DialogueContent dialogue;
};
static std::atomic<uint64_t> baseAddress,originalDraw;
static std::atomic<bool> contextActive,drawRequested,mainMenuZoomEnabled;
static std::atomic<bool> chestFullView;
static std::atomic<unsigned> routes;
static std::atomic<int> requestedPage{-1};
static std::atomic<uint64_t> journalScope;
static std::mutex snapshotMutex;
static Snapshot latest;
enum class StackSplit { None, One, Half };
struct Touch {
    uint64_t menu=0,serial=0;
    unsigned slot=0;
    int x=0,y=0;
    uint64_t dialogueToken=0;
    int scrollDelta=0;
    StackSplit split=StackSplit::None;
    ChestAction chestAction=ChestAction::None;
    int recipeIndex=-1;
    BagAction bagAction=BagAction::None;
    int bagIndex=-1;
    uint64_t contentFrame=0;
    int bagDestination=-1;
};
struct TouchBatch {
    std::array<Touch,32> values{};
    unsigned count=0;
    const Touch* begin() const{return values.data();}
    const Touch* end() const{return values.data()+count;}
    bool empty() const{return count==0;}
    void clear(){count=0;}
};
static TouchBatch pendingTouches;
static uint64_t chestEventSerial,bagEventSerial;
struct Runtime {
    uint64_t player=0,menu=0,menuLocation=0,location=0,target=0,frames=0;
    uint64_t zoomTarget=0;
    uint32_t zoomRoot=0;
    int zoomWidth=0,zoomHeight=0;
    uint64_t journal=0,calendar=0,inventoryHeld=0;
    uint64_t targetMenu=0;
    uint64_t chestContext=0;
    ChestFeedback feedback;
    BagFeedback bagFeedback;
    uint64_t atlasFrame=0,atlasEvent=0;
    WorkbenchItems atlasItems{};
    WorkbenchItems recipeItems{};
    uint64_t recipeMenu=0,recipeFrame=0;
    std::vector<WorkbenchRecipe> recipes;
    int craftResult=0,craftedIndex=-1;
    bool targetAtlas=false,mapPortraitDrawn=false;
    uint32_t menuRoot=0,journalRoot=0,calendarRoot=0,targetRoot=0,heldRoot=0;
    int calendarDate=0;
    std::chrono::steady_clock::time_point notebookSample{};
    int width=0,height=0,capacity=0,targetTab=-1,targetPage=-1,page=-1;
    int pointerX=-1,pointerY=0,inventoryOrigin=-1;
};
static Runtime runtime;
struct DrawScope {uint64_t menu=0,batch=0;bool routed=false;};
static thread_local DrawScope drawScope;
struct MainMenuScope {uint64_t menu=0,batch=0,device=0,ui=0;int width=0,height=0;};
static thread_local MainMenuScope mainMenuScope;
struct MenuTouchProjection {
    uint64_t menu=0;
    int width=0,height=0,left=0,top=0,tab=-1;
    float scale=1;
    std::array<int,4> bounds{};
};
static thread_local MenuTouchProjection menuProjection;
static std::atomic<bool> mainMenuTouchActive;
template<class T>static T get(uint64_t address){T v{};if(address)std::memcpy(&v,reinterpret_cast<const void*>(address),sizeof v);return v;}
static uint64_t p(uint64_t address){return get<uint64_t>(address);}
static int i(uint64_t address){return get<int32_t>(address);}
static bool isChestMenu(uint64_t base,uint64_t menu){
    return p(menu)==base+itemGrabType&&i(menu+itemGrabSource)==chestSource&&!get<uint8_t>(menu+shippingBin);
}
static int net(uint64_t owner,unsigned offset){auto field=p(owner+offset);return field?i(field+0x68):0;}
template<class R=void,class... A>static R invoke(uint64_t base,uint64_t offset,A... args){return reinterpret_cast<R(*)(A...)>(base+offset)(args...);}
template<class R=void,class... A>static R menuCall(uint64_t menu,unsigned slot,A... args){
    auto table=p(p(menu)+8);
    return invoke<R>(p(table+slot),0,menu+get<uint8_t>(table+slot+8),args...);
}
template<uint64_t Method>static void routeDraw(uint64_t menu,uint64_t batch) {
    if(drawScope.menu==menu&&drawScope.batch==batch){drawScope.routed=true;return;}
    invoke(baseAddress.load(std::memory_order_acquire),Method,menu,batch);
}
static void drawMainMenu(uint64_t menu,uint64_t batch);
struct Hook {unsigned flag;uint64_t slot,original;void (*function)(uint64_t,uint64_t);};
constexpr Hook hooks[]{
    {Dialogue,0xc7c99b8,0x177c3d0,routeDraw<0x177c3d0>},
    {GameMenu,0xc7cc270,0x17984b0,drawMainMenu},
    {Journal,0xc7d4238,0x1813e70,routeDraw<0x1813e70>},
    {Fishing,0xc7c4cc0,0x1729c40,routeDraw<0x1729c40>},
    {Chest,0xc7cdbd0,0x17ba310,routeDraw<0x17ba310>},
};
static void releaseTarget(uint64_t base){
    {std::lock_guard<std::mutex> lock(snapshotMutex);latest={};}
    if(runtime.target)invoke(base,0xb6dd0,runtime.target); // GraphicsResource.Dispose
    if(runtime.targetRoot)invoke(base,0x27c730,&runtime.targetRoot); // GCHandle.Free
    runtime.target=0;runtime.atlasFrame=0;runtime.mapPortraitDrawn=false;
}
static void releaseMenu(uint64_t base){
    if(runtime.menuRoot)invoke(base,0x27c730,&runtime.menuRoot);
    runtime.menu=0;
}
static void releaseJournal(uint64_t base){
    if(runtime.journalRoot)invoke(base,0x27c730,&runtime.journalRoot);
    runtime.journal=0;
}
static void releaseCalendar(uint64_t base){
    if(runtime.calendarRoot)invoke(base,0x27c730,&runtime.calendarRoot);
    runtime.calendar=0;
}
static void releaseZoom(uint64_t base){
    if(runtime.zoomTarget)invoke(base,0xb6dd0,runtime.zoomTarget);
    if(runtime.zoomRoot)invoke(base,0x27c730,&runtime.zoomRoot);
    runtime.zoomTarget=0;runtime.zoomWidth=runtime.zoomHeight=0;
}
static void release(uint64_t base){
    releaseZoom(base);
    releaseTarget(base);
    releaseMenu(base);
    releaseJournal(base);
    releaseCalendar(base);
    {std::lock_guard<std::mutex> lock(snapshotMutex);pendingTouches.clear();}
    runtime={};
}
static std::array<int,4> rect(uint64_t component){std::array<int,4> r{};if(component)std::memcpy(r.data(),reinterpret_cast<void*>(component+0x10),sizeof r);return r;}
static uint64_t element(uint64_t list,int index){
    if(!list||index<0||index>=i(list+0x18))return 0;
    auto array=p(list+0x10),data=array?p(array+0x10):0;return data?p(data+index*8):0;
}
static uint64_t serial(uint64_t target){
    auto native=target?p(target+0x50):0;
    return native&&get<uint32_t>(native+8)==0x00584554?p(native+0x80):0;
}
static uint64_t menuPageObject(uint64_t menu,int tab){return element(p(menu+0x88),tab);}
static uint64_t farmerItems(uint64_t base){return invoke<uint64_t>(base,0x13b4cd0,runtime.player);}
static int inventoryCount(uint64_t base,uint64_t inventory){
    return inventory?invoke<int>(base,0x15a7a00,inventory):0;
}
static uint64_t inventoryItem(uint64_t base,uint64_t inventory,int index){
    return invoke<uint64_t>(base,0x15a7a20,inventory,index);
}
static int selectedSlot(uint64_t base,uint64_t player){return invoke<int>(base,0x13b8c00,player);}
static void selectSlot(uint64_t base,uint64_t player,int index){
    if(selectedSlot(base,player)!=index)invoke(base,0x13b9120,player,index); // Farmer.CurrentToolIndex
}
static uint64_t chestInventory(uint64_t menu){auto grid=p(menu+0xc8);return grid?p(grid+0x98):0;}
static int chestCapacity(uint64_t menu){
    auto grid=p(menu+0xc8),slots=grid?p(grid+0x88):0;
    return slots?std::clamp(i(slots+0x18),0,chestSlotLimit):0;
}
static void readWorkbenchItems(uint64_t base,uint64_t inventory,int capacity,WorkbenchItem* out){
    int size=std::min(capacity,inventoryCount(base,inventory));
    for(int n=0;n<size;n++){
        auto item=inventoryItem(base,inventory,n);
        if(item)out[n]={item,p(item+0x78),menuCall<int>(item,0x390),net(item,0x90),net(item,0x68)};
    }
}
static WorkbenchItems workbenchItems(uint64_t base,uint64_t chest){
    WorkbenchItems items{};
    readWorkbenchItems(base,farmerItems(base),runtime.capacity,items.data());
    if(chest)readWorkbenchItems(base,chestInventory(chest),chestCapacity(chest),items.data()+bagSlotCount);
    return items;
}
static void keepInventoryItem(uint64_t base,uint64_t item){
    if(runtime.inventoryHeld==item)return;
    auto root=item?invoke<uint32_t>(base,0x27c700,item):0;
    if(runtime.heldRoot)invoke(base,0x27c730,&runtime.heldRoot);
    runtime.inventoryHeld=item;runtime.heldRoot=root;
    if(!item)runtime.inventoryOrigin=-1;
}
struct Point {float x,y;};
static void returnItem(uint64_t base,uint64_t player,uint64_t location,uint64_t item){
    if(!item)return;
    auto remainder=invoke<uint64_t>(base,0x13bf2f0,player,item); // Farmer.addItemToInventory
    if(remainder){
        auto position=invoke<Point>(base,0x1223310,player); // standing position
        int facing=menuCall<int>(player,0xc0);
        invoke(base,0x14789d0,remainder,position,facing,location,-1,0); // createItemDebris
    }
}
static uint64_t inventoryGrid(uint64_t page){return page?p(page+0x68):0;}
static uint64_t gridSlot(uint64_t grid,int slot){return grid?element(p(grid+0x88),slot):0;}
static void settleItems(uint64_t base,uint64_t location){
    if(!location)location=runtime.location;
    if(runtime.inventoryHeld){
        auto inventory=invoke<uint64_t>(base,0x13b4cd0,runtime.player); // Farmer.Items
        int size=inventory?invoke<int>(base,0x15a7a00,inventory):0; // Inventory.Count
        int origin=runtime.inventoryOrigin;
        if(origin>=0&&origin<runtime.capacity&&origin<size&&!invoke<uint64_t>(base,0x15a7a20,inventory,origin)){
            // Returning an item to its own slot should not trigger pickup effects.
            invoke(base,0x15a7a40,inventory,origin,runtime.inventoryHeld); // Inventory.set_Item
        }else returnItem(base,runtime.player,location,runtime.inventoryHeld);
        keepInventoryItem(base,0);
    }
    auto crafting=runtime.menu?menuPageObject(runtime.menu,4):0;
    if(crafting&&p(crafting)==base+craftingType){
        auto held=p(crafting+0x88);
        if(held){
            returnItem(base,runtime.player,location,held);
            uint64_t empty=0;
            std::memcpy(reinterpret_cast<void*>(crafting+0x88),&empty,sizeof empty);
        }
    }
}
static std::array<int,4> bounds(uint64_t base,uint64_t menu,int tab,MenuRoute route) {
    if(route==Dialogue)return {i(menu+0xa8),i(menu+0xac),i(menu+0xb8),i(menu+0xbc)};
    if(route==Fishing){
        // The first-catch guide starts 200 px left of the track, or sits
        // on its right when the original panel faces the other way.
        return {i(menu+0x28)-224,i(menu+0x2c)-72,616,720};
    }
    if(tab==3){
        // MapPage.drawBackground uses its region texture, not the GameMenu bounds.
        auto map=element(p(menu+0x88),3);
        if(map&&p(map)==base+mapType){
            int w=i(map+0xac),h=i(map+0xb0);
            if(w>0&&w<=1024&&h>0&&h<=1024)return {i(map+0xa4)-32,i(map+0xa8)-96,w*4+64,h*4+128};
        }
    }
    return {i(menu+0x28),i(menu+0x2c),i(menu+0x30),i(menu+0x34)};
}
static bool contains(const std::array<int,4>& b,int x,int y){
    return b[2]>0&&b[3]>0&&x>=b[0]&&y>=b[1]&&x<b[0]+b[2]&&y<b[1]+b[3];
}
static bool mainMenuTap(uint64_t base,uint64_t game,uint16_t u,uint16_t v){
    const auto projection=menuProjection;
    auto menu=p(base+activeMenuField);
    if(!menu||menu!=projection.menu||p(menu)!=base+gameMenuType||i(menu+0x68)!=projection.tab)return false;
    auto ui=p(game+0xd8);
    if(!ui||i(ui+0x58)!=projection.width||i(ui+0x5c)!=projection.height||!mtl_companion_ui_point)return false;
    double x=0,y=0;
    if(!mtl_companion_ui_point(projection.width,projection.height,u/65535.0,v/65535.0,&x,&y))return false;
    int mx=int(std::floor((x-projection.left)/projection.scale));
    int my=int(std::floor((y-projection.top)/projection.scale));
    if(!contains(projection.bounds,mx,my)){
        bool tabHit=false;
        for(int n=0;n<10;n++)tabHit|=contains(rect(element(p(menu+0x80),n)),mx,my);
        if(!tabHit&&!contains(rect(p(menu+0x48)),mx,my))return false;
    }
    invoke(base,0x1447280); // PushUIMode, same coordinate space as GameMenu.draw
    invoke(base,0x1454880,mx,my);
    menuCall(menu,0x220,mx,my); // performHoverAction
    menuCall(menu,0x1b0,mx,my,1); // receiveLeftClick
    invoke(base,0x14475c0);
    return true;
}
static std::u16string dialogueString(uint64_t string){
    if(!string)return {};
    int length=i(string+0x10);
    if(length<=0||length>1024)return {};
    return std::u16string(reinterpret_cast<const char16_t*>(string+0x14),length);
}
static std::u16string displayName(uint64_t item){
    return item?dialogueString(menuCall<uint64_t>(item,0x350)):std::u16string{};
}
static DialogueContent dialogueContent(uint64_t base,uint64_t menu){
    DialogueContent content;
    // DialogueBox.draw uses this getter for both the question and NPC text.
    content.transitioning=get<uint8_t>(menu+0xda)!=0;
    content.expectsChoices=get<uint8_t>(menu+0xde)!=0;
    auto dialogue=p(menu+0x70),speaker=dialogue?p(dialogue+0x50):0;
    if(speaker)content.speaker=dialogueString(invoke<uint64_t>(base,0x19ac680,speaker)); // Same localized name as DialogueBox.drawPortrait
    if(!p(menu+0x68)&&!dialogue)return content;
    content.text=dialogueString(invoke<uint64_t>(base,0x17798c0,menu));
    if(content.text.empty())return content;
    content.canAdvance=!content.expectsChoices&&!content.transitioning&&i(menu+0xc8)<=0;
    if(content.expectsChoices){ // isQuestion
        auto responses=p(menu+0x80),components=p(menu+0xa0);
        auto data=responses?p(responses+0x10):0;
        auto length=responses?p(responses+0x20):0;
        int count=i(length);
        if(!data||count<1||count>32||!components||i(components+0x18)!=count)return content;
        content.choices.resize(count);
        for(int n=0;n<count;n++){
            auto component=element(components,n);
            int index=component?i(component+0x48):-1;
            if(index<0||index>=count||!content.choices[index].label.empty()){content.choices.clear();return content;}
            auto response=p(data+index*8);
            if(!response){content.choices.clear();return content;}
            auto& choice=content.choices[index];
            choice.label=dialogueString(p(response+0x18)); // Response.responseText
            choice.hit=rect(component);
            if(choice.label.empty()||choice.hit[2]<=0||choice.hit[3]<=0){content.choices.clear();return content;}
        }
        content.selected=i(menu+0xd0);
        content.acceptsChoices=!get<uint8_t>(menu+0xda)&&i(menu+0xc8)<=0
            &&i(menu+0xc4)>=int(content.text.size())-1;
    }
    // A box can reuse its render target for a different prompt. Bind touches
    // to the text and hit geometry the player actually saw.
    uint64_t token=14695981039346656037ull;
    auto mix=[&](uint64_t word){token=(token^word)*1099511628211ull;};
    // Two consecutive native pages can have identical wording.
    const auto lines=p(menu+0x68),segments=p(menu+0x78);
    mix(lines?uint32_t(i(lines+0x18)):0);mix(segments?uint32_t(i(segments+0x18)):0);
    if(dialogue)mix(uint32_t(i(dialogue+0x18)));
    for(char16_t c:content.speaker)mix(c);
    mix(0);
    for(char16_t c:content.text)mix(c);
    for(const auto& choice:content.choices){
        mix(0);
        for(char16_t c:choice.label)mix(c);
        for(int coordinate:choice.hit)mix(uint32_t(coordinate));
    }
    content.token=token?token:1;
    return content;
}
static void drawDialoguePortrait(uint64_t base,uint64_t menu,uint64_t batch,uint64_t options,Snapshot& value){
    auto dialogue=p(menu+0x70);
    auto speaker=dialogue?p(dialogue+0x50):0;
    if(!speaker||!get<uint8_t>(dialogue+0x34)||!get<uint8_t>(options+0x12))return;
    auto texture=p(dialogue+0x60); // Dialogue portrait override
    if(!texture)texture=invoke<uint64_t>(base,0x19a6e90,speaker); // NPC.Portrait
    if(!texture)return;
    int index=invoke<int>(base,0x12f0c00,dialogue);
    int width=invoke<int>(base,0xc99f0,texture),height=invoke<int>(base,0xc9a00,texture);
    if(width<64||height<64||width>4096||height>4096)return;
    if(index<0||index>=(width/64)*(height/64))index=0;
    auto frame=invoke<std::array<int,4>>(base,0x1487b40,texture,index,64,64);
    if(frame[0]<0||frame[1]<0||frame[0]+64>width||frame[1]+64>height)frame={0,0,64,64};
    const std::array<int,5> source{frame[0],frame[1],64,64,1}; // Nullable<Rectangle>
    value.dialogue.portrait={0,0,256,256};
    value.dialogue.portraitID=texture^(uint64_t(index+1)<<48);
    invoke(base,0xc17e0,batch,texture,uint64_t(0),uint64_t(256)|(uint64_t(256)<<32),
           source.data(),uint32_t(0xffffffff));
}
static void tapDialogue(uint64_t base,uint64_t menu,int x,int y,const DialogueContent& content) {
    if(!contains(bounds(base,menu,-1,Dialogue),x,y))return;
    if(content.expectsChoices){
        if(!content.acceptsChoices)return;
        auto responses=p(menu+0xa0);
        int selected=-1;
        for(int n=0;n<32;n++){
            auto response=element(responses,n);
            if(!response)break;
            if(contains(rect(response),x,y)){selected=i(response+0x48);break;}
        }
        // The gamepad may already highlight an answer. Only confirm a row
        // that was actually touched and selected by the original hover code.
        if(selected<0)return;
        invoke(base,0x177a7d0,menu,x,y); // performHoverAction
        if(i(menu+0xd0)!=selected)return;
    }else{
        if(!content.canAdvance)return;
        // The lower screen already shows the full native page. Bring the
        // stock typewriter to its end, then send exactly one native click.
        auto text=invoke<uint64_t>(base,0x17798c0,menu);
        const int end=text?i(text+0x10)-1:0;
        if(end>i(menu+0xc4))std::memcpy(reinterpret_cast<void*>(menu+0xc4),&end,sizeof end);
    }
    invoke(base,0x1779f40,menu,x,y,1); // receiveLeftClick
}
static void confirmDialogue(uint64_t base,uint64_t menu) {
    auto content=dialogueContent(base,menu);
    if(content.text.empty()||content.transitioning)return;
    if(content.expectsChoices){
        if(content.selected<0||content.selected>=int(content.choices.size()))return;
        auto [x,y,w,h]=content.choices[content.selected].hit;
        invoke(base,0x1779f40,menu,x+w/2,y+h/2,1); // Native selected answer
        return;
    }
    auto [x,y,w,h]=bounds(base,menu,-1,Dialogue);
    if(contextActive.load(std::memory_order_acquire))tapDialogue(base,menu,x+w/2,y+h/2,content);
    else invoke(base,0x1779f40,menu,x+w/2,y+h/2,1);
}
static void createPassiveMenu(uint64_t base,uint64_t location) {
    if(runtime.menu)return;
    uint8_t preventClose=get<uint8_t>(base+0xc95e844);
    auto cursor=invoke<uint64_t>(base,0x14547a0); // getMousePositionRaw
    runtime.menu=invoke<uint64_t>(base,0x1796080,uint64_t(0),uint64_t(0)); // GameMenu(false)
    std::memcpy(reinterpret_cast<void*>(base+0xc95e844),&preventClose,1);
    if(invoke<uint64_t>(base,0x14547a0)!=cursor)
        invoke(base,0x1454880,int32_t(cursor),int32_t(cursor>>32));
    runtime.menuRoot=invoke<uint32_t>(base,0x27c700,runtime.menu); // strong GCHandle.Alloc
    runtime.menuLocation=location;
}
// BRUTE stores dictionary keys and values in separate managed arrays.
template<class Value,class Visitor> static void eachDictionary(uint64_t dict,int limit,Visitor visit){
    if(!dict)return;
    int count=i(dict+0x40);
    if(count<0||count>limit)return;
    auto hashes=p(p(dict+0x18)+0x10),keys=p(p(dict+0x20)+0x10),values=p(p(dict+0x28)+0x10);
    if(!hashes||!keys||!values)return;
    for(int n=0;n<count;n++)if(get<uint32_t>(hashes+n*8)&0x80000000u)
        visit(p(keys+n*8),get<Value>(values+n*sizeof(Value)));
}
static std::vector<WorkbenchRecipe> recipeBook(uint64_t base,uint64_t crafting){
    std::vector<WorkbenchRecipe> recipes;
    auto pages=p(crafting+0x90); // CraftingPage.pagesOfCraftingRecipes
    if(!pages)return recipes;
    const int pageCount=std::clamp(i(pages+0x18),0,32);
    for(int page=0;page<pageCount;page++){
        eachDictionary<uint64_t>(element(pages,page),128,[&](uint64_t component,uint64_t recipe){
            if(!component||!recipe||p(recipe)!=base+0xc77dfd0||recipes.size()>=256)return;
            auto area=rect(component);
            if(area[2]<=0||area[3]<=0)return;
            WorkbenchRecipe entry;
            entry.recipe=recipe;entry.page=page;entry.x=area[0]+area[2]/2;entry.y=area[1]+area[3]/2;
            entry.name=dialogueString(p(recipe+0x18)); // CraftingRecipe.DisplayName
            if(entry.name.empty())entry.name=dialogueString(p(recipe+0x10));
            entry.ready=invoke<bool>(base,0x125e9e0,recipe,uint64_t(0)); // doesFarmerHaveIngredientsInInventory
            eachDictionary<int>(p(recipe+0x28),32,[&](uint64_t ingredient,int need){
                if(!ingredient||need<=0)return;
                auto name=dialogueString(invoke<uint64_t>(base,0x12621b0,recipe,ingredient)); // getNameFromIndex
                if(name.empty())name=dialogueString(ingredient);
                int have=invoke<int>(base,0x13c3ef0,runtime.player,ingredient); // Farmer.getItemCountInInventory
                entry.ingredients.push_back({std::move(name),have,need});
            });
            recipes.push_back(std::move(entry));
        });
    }
    return recipes;
}
static void craftOne(uint64_t base,uint64_t crafting,const WorkbenchRecipe& recipe,const WorkbenchItems& before){
    if(!invoke<bool>(base,0x125e9e0,recipe.recipe,uint64_t(0))){runtime.craftResult=2;return;}
    if(std::all_of(before.begin(),before.begin()+runtime.capacity,[](const auto& item){return item.item!=0;})){
        runtime.craftResult=3;return;
    }
    int previousPage=i(crafting+0x98);
    std::memcpy(reinterpret_cast<void*>(crafting+0x98),&recipe.page,sizeof recipe.page);
    menuCall(crafting,0x1b0,recipe.x,recipe.y,1); // CraftingPage.receiveLeftClick
    std::memcpy(reinterpret_cast<void*>(crafting+0x98),&previousPage,sizeof previousPage);
    settleItems(base,runtime.location);
    runtime.craftResult=workbenchItems(base,0)!=before?1:4;
}
static void sampleRecipeBook(uint64_t base,uint64_t location,const TouchBatch& touches){
    invoke(base,0x1447280); // PushUIMode
    createPassiveMenu(base,location);
    auto crafting=menuPageObject(runtime.menu,4);
    if(crafting&&p(crafting)==base+craftingType){
        auto items=workbenchItems(base,0);
        bool requested=false;
        for(const auto& touch:touches)if(touch.serial==runtime.recipeFrame&&touch.recipeIndex>=0&&
            size_t(touch.recipeIndex)<runtime.recipes.size()){
            runtime.craftedIndex=touch.recipeIndex;
            craftOne(base,crafting,runtime.recipes[touch.recipeIndex],items);
            items=workbenchItems(base,0);requested=true;
            break;
        }
        if(runtime.recipeMenu!=crafting||runtime.recipeItems!=items||requested){
            if(!requested){runtime.craftResult=0;runtime.craftedIndex=-1;}
            runtime.recipeMenu=crafting;runtime.recipeItems=items;
            runtime.recipes=recipeBook(base,crafting);
            Snapshot value;
            value.page=quickCraftPage;value.frames=runtime.recipeFrame=++runtime.frames;
            value.recipes=runtime.recipes;value.craftResult=runtime.craftResult;value.craftedIndex=runtime.craftedIndex;
            std::lock_guard<std::mutex> lock(snapshotMutex);latest=std::move(value);
        }
    }
    invoke(base,0x14475c0); // PopUIMode
}
static uint64_t createJournal(uint64_t base){
    if(!runtime.journal){
        auto cursor=invoke<uint64_t>(base,0x14547a0);
        runtime.journal=invoke<uint64_t>(base,0x1810cd0,uint64_t(0)); // QuestLog()
        runtime.journalRoot=invoke<uint32_t>(base,0x27c700,runtime.journal);
        if(invoke<uint64_t>(base,0x14547a0)!=cursor)
            invoke(base,0x1454880,int32_t(cursor),int32_t(cursor>>32));
    }
    return runtime.journal;
}
static uint64_t createCalendar(uint64_t base){
    if(!runtime.calendar){
        auto cursor=invoke<uint64_t>(base,0x14547a0);
        runtime.calendar=invoke<uint64_t>(base,0x1720470,uint64_t(0),false); // Billboard(false)
        runtime.calendarRoot=invoke<uint32_t>(base,0x27c700,runtime.calendar);
        if(invoke<uint64_t>(base,0x14547a0)!=cursor)
            invoke(base,0x1454880,int32_t(cursor),int32_t(cursor>>32));
    }
    return runtime.calendar;
}
template<class R=uint64_t>static R questMethod(uint64_t base,uint64_t quest,unsigned ordinal){
    auto interfaceType=p(p(base+0xbad0188)); // IQuest, as dispatched by QuestLog.draw
    if(!interfaceType||!quest)return 0;
    auto method=invoke<uint64_t>(base,0xe80,quest,interfaceType,ordinal);
    return method?invoke<R>(p(method),0,quest+get<uint8_t>(method+8)):R{};
}
static void sampleCalendar(uint64_t base,uint64_t calendar,Snapshot& value){
    auto days=p(calendar+0x80);
    for(int day=0;day<28;day++){
        NotebookRow row;
        row.hit=rect(element(days,day));
        const auto [x,y,w,h]=row.hit;
        if(w>0&&h>0){
            invoke(base,0x1722d60,calendar,x+w/2,y+h/2); // Billboard.performHoverAction
            row.detail=dialogueString(p(calendar+0x88));
        }
        value.notes.push_back(std::move(row));
    }
    // The selected date's text is drawn separately at a readable size.
    invoke(base,0x1722d60,calendar,-1,-1);
}
static void sampleMap(uint64_t base,uint64_t location,Snapshot& value){
    if(location)value.locationName=dialogueString(invoke<uint64_t>(base,0x14c6c60,location));
    // These are the stock MapPage's PositionData and 4x Valley texture coordinates.
    struct PositionData {uint64_t area,location,tile;uint8_t valid,padding[7];};
    static_assert(sizeof(PositionData)==32);
    auto position=[&](uint64_t place,uint64_t tile){
        return invoke<PositionData>(base,0x1bbd930,place,tile);
    };
    auto farm=position(invoke<uint64_t>(base,0x1464ff0),uint64_t(0));
    if(!farm.valid||!farm.area)return;
    auto place=invoke<uint64_t>(base,0x1220660,runtime.player); // Character.currentLocation
    auto tile=invoke<uint64_t>(base,0x1220460,runtime.player); // Character.TilePoint
    auto point=position(place,tile);
    if(!point.valid||!point.area||p(point.area+0x38)!=p(farm.area+0x38))return;
    auto pixel=invoke<Point>(base,0x1bbbc10,&point); // PositionData.GetMapPixelPosition
    if(!std::isfinite(pixel.x)||!std::isfinite(pixel.y)||pixel.x<0||pixel.x>=1200||pixel.y<0||pixel.y>=720)return;
    value.mapPoint={int(std::lround(pixel.x)),int(std::lround(pixel.y))};
    value.mapLocated=true;
}
static void sampleNotebook(uint64_t base,uint64_t location,int page){
    auto now=std::chrono::steady_clock::now();
    if(now-runtime.notebookSample<std::chrono::milliseconds(360))return;
    runtime.notebookSample=now;
    Snapshot value;
    value.page=page;value.frames=++runtime.frames;
    invoke(base,0x1447280); // stock data constructors use the native UI viewport
    if(page==socialPage){
        createPassiveMenu(base,location);
        auto social=menuPageObject(runtime.menu,2);
        auto entries=p(social+0x98);
        const int count=std::clamp(i(entries+0x18),0,128);
        for(int n=0;n<count;n++){
            auto entry=element(entries,n);
            if(!entry||p(entry)!=base+0xc7d62b8||get<uint8_t>(entry+0x39))continue;
            NotebookRow row;
            row.kind=get<uint8_t>(entry+0x30)!=0;
            row.name=row.kind?dialogueString(p(entry+0x28)):u"???";
            if(row.kind){
                row.sprite=dialogueString(p(entry+0x20)); // SocialEntry.InternalName
                auto friendship=p(entry+0x48);
                row.level=friendship?std::clamp(net(friendship,0x10)/250,0,14):0;
                row.gifts=friendship?std::clamp(net(friendship,0x18),0,2):0;
                row.talked=friendship&&invoke<bool>(base,0x143c2d0,friendship);
                row.lockedHearts=get<uint8_t>(entry+0x31)&&row.level<9&&
                    !invoke<bool>(base,0x18455b0,entry)&&!invoke<bool>(base,0x18455c0,entry)&&
                    !invoke<bool>(base,0x18455e0,entry);
            }
            if(!row.name.empty())value.notes.push_back(std::move(row));
        }
        std::stable_sort(value.notes.begin(),value.notes.end(),[](const auto& a,const auto& b){
            return a.kind!=b.kind?a.kind>b.kind:a.level>b.level;
        });
    }else if(journalPage(page)){
        auto log=createJournal(base);
        auto quests=menuCall<uint64_t>(log,0x2c0); // QuestLog.GetAllQuests
        const int count=std::clamp(i(quests+0x18),0,128);
        for(int n=0;n<count;n++){
            auto quest=element(quests,n);
            NotebookRow row;
            row.name=dialogueString(questMethod(base,quest,0)); // IQuest.GetName
            if(row.name.empty())continue;
            row.detail=dialogueString(questMethod(base,quest,1)); // IQuest.GetDescription
            auto objectives=questMethod(base,quest,2); // QuestLog._objectiveText
            for(int j=0,lines=std::clamp(i(objectives?objectives+0x18:0),0,24);j<lines;j++){
                auto line=dialogueString(element(objectives,j));
                if(line.empty())continue;
                if(!row.objective.empty())row.objective+=u'\n';
                row.objective+=line;
            }
            row.kind=questMethod<bool>(base,quest,6)?2:questMethod<bool>(base,quest,5)?1:0;
            row.level=questMethod<bool>(base,quest,7)?std::max(0,questMethod<int>(base,quest,8)):0;
            value.notes.push_back(std::move(row));
        }
    }
    invoke(base,0x14475c0);
    {std::lock_guard<std::mutex> lock(snapshotMutex);latest=std::move(value);}
}
static void journalClick(uint64_t base,uint64_t menu,const Touch& touch){
    if(contains(rect(p(menu+0x48)),touch.x,touch.y))return;
    // QuestLog.receiveLeftClick requires the current menu. Supply it only
    // during this native handler, between world frames. Sampling skips this
    // scope, and a genuine new menu created by the handler takes priority.
    auto *active=reinterpret_cast<uint64_t*>(base+activeMenuField);
    journalScope.fetch_add(1,std::memory_order_acq_rel);
    __atomic_store_n(active,menu,__ATOMIC_RELEASE);
    menuCall(menu,touch.slot,touch.x,touch.y,1);
    if(__atomic_load_n(active,__ATOMIC_ACQUIRE)==menu)__atomic_store_n(active,uint64_t(0),__ATOMIC_RELEASE);
    journalScope.fetch_add(1,std::memory_order_release);
}
static int inventoryIndex(uint64_t grid,int capacity,const Touch& touch){
    for(int n=0;n<capacity;n++)if(contains(rect(gridSlot(grid,n)),touch.x,touch.y))return n;
    return -1;
}
static int splitBackpackStack(uint64_t base,uint64_t inventory,int index,int size){
    auto item=inventoryItem(base,inventory,index);
    if(!item||menuCall<int>(item,0x140)<=1)return 0;
    int count=menuCall<int>(item,0x390);
    if(count<2)return 0;
    // Search the selected row first, wrapping to other unlocked rows.
    for(int n=0;n<size;n++){
        int destination=(index/12*12+n)%size;
        if(invoke<uint64_t>(base,0x15a7a20,inventory,destination))continue;
        auto split=invoke<uint64_t>(base,0x15b1330,item); // Item.getOne
        if(!split||split==item)return 0;
        menuCall(split,0x3a0,count/2);
        invoke(base,0x15a7a40,inventory,destination,split);
        menuCall(item,0x3a0,count-count/2);
        return count/2;
    }
    return 0;
}
static bool canMerge(const WorkbenchItem& to,const WorkbenchItem& from){
    return to.item&&from.item&&to.item!=from.item&&from.count>0&&
           to.quality==from.quality&&to.count<menuCall<int>(to.item,0x140)&&
           menuCall<bool>(to.item,0x330,from.item); // Item.canStackWith
}
static int mergeBackpackStack(uint64_t base,uint64_t inventory,int index,int size,const WorkbenchItems& before){
    auto to=before[index];
    int moved=0;
    for(int n=0;n<size;n++){
        const auto& from=before[n];
        if(!canMerge(to,from))continue;
        int left=menuCall<int>(to.item,0x170,from.item); // Item.addToStack
        if(left>=from.count||left<0)continue;
        if(left)menuCall(from.item,0x3a0,left);
        else invoke(base,0x15a7a40,inventory,n,uint64_t(0));
        to.count+=from.count-left;
        moved+=from.count-left;
    }
    return moved;
}
static int moveBackpackSlot(uint64_t base,uint64_t inventory,int from,int to,const WorkbenchItems& before){
    const auto &source=before[from],&destination=before[to];
    if(!source.item||from==to||source.item==destination.item)return 0;
    if(canMerge(destination,source)){
        int left=menuCall<int>(destination.item,0x170,source.item); // Item.addToStack
        if(left>=source.count||left<0)return 0;
        if(left)menuCall(source.item,0x3a0,left);
        else invoke(base,0x15a7a40,inventory,from,uint64_t(0));
        return source.count-left;
    }
    // Keep both Item references rooted across the native setters.
    auto root=invoke<uint32_t>(base,0x27c700,source.item);
    auto other=destination.item?invoke<uint32_t>(base,0x27c700,destination.item):0;
    if(root&&(!destination.item||other)){
        invoke(base,0x15a7a40,inventory,from,destination.item);
        invoke(base,0x15a7a40,inventory,to,source.item);
    }
    if(root)invoke(base,0x27c730,&root);
    if(other)invoke(base,0x27c730,&other);
    return 0;
}
static bool bagInput(uint64_t base,const Touch& touch){
    if(touch.bagAction==BagAction::None||!touch.contentFrame||touch.contentFrame!=runtime.atlasFrame||
       invoke<bool>(base,0x13b8e00,runtime.player))return false; // Farmer.UsingTool
    auto inventory=farmerItems(base);
    int size=std::min(runtime.capacity,inventoryCount(base,inventory));
    if(!inventory||size<=0||touch.bagIndex<0||touch.bagIndex>=size)return false;
    auto before=workbenchItems(base,0);
    if(touch.bagAction==BagAction::Equip){
        int slot=touch.bagIndex;
        if(!before[slot].item||!(before[slot]==runtime.atlasItems[slot])||
           !invoke<bool>(base,0x13b8de0,runtime.player))return false; // Farmer.CanMove
        selectSlot(base,runtime.player,slot);
        return true;
    }
    if(before!=runtime.atlasItems)return false;
    if(touch.bagAction==BagAction::Move&&(touch.bagDestination<0||touch.bagDestination>=size||
       touch.bagIndex==touch.bagDestination||!before[touch.bagIndex].item))return false;
    int equipped=selectedSlot(base,runtime.player);
    BagFeedback feedback;
    feedback.sequence=++bagEventSerial;feedback.action=touch.bagAction;
    switch(touch.bagAction){
        case BagAction::Split:feedback.amount=splitBackpackStack(base,inventory,touch.bagIndex,size);break;
        case BagAction::Merge:feedback.amount=mergeBackpackStack(base,inventory,touch.bagIndex,size,before);break;
        case BagAction::Move:
            feedback.amount=moveBackpackSlot(base,inventory,touch.bagIndex,touch.bagDestination,before);
            break;
        case BagAction::Organize:
            invoke(base,0x17b7a00,inventory); // ItemGrabMenu.organizeItemsInList
            break;
        default:break;
    }
    auto after=workbenchItems(base,0);
    if(equipped>=0&&equipped<size&&before[equipped].item&&!(before[equipped]==after[equipped])){
        // Sorting moves inventory entries without moving the toolbar index.
        // Keep the same item in hand; a merge can consume it into the destination.
        const auto& held=before[equipped];
        auto end=after.begin()+size;
        auto found=std::find_if(after.begin(),end,[&](const auto& item){return item.item==held.item;});
        if(found==end&&touch.bagAction==BagAction::Merge&&after[touch.bagIndex].item)found=after.begin()+touch.bagIndex;
        if(found==end&&touch.bagAction==BagAction::Move&&equipped==touch.bagIndex&&feedback.amount>0)
            found=after.begin()+touch.bagDestination;
        if(found==end&&touch.bagAction==BagAction::Organize&&held.qualified){
            found=std::find_if(after.begin(),end,[&](const auto& item){
                return item.item&&item.qualified==held.qualified&&item.quality==held.quality;
            });
        }
        if(found!=end)selectSlot(base,runtime.player,int(found-after.begin()));
    }
    for(int n=0;n<size;n++){
        feedback.changed[n]=!(before[n]==after[n]);
        if(touch.bagAction==BagAction::Organize&&feedback.changed[n])++feedback.amount;
    }
    runtime.bagFeedback=feedback;
    return true;
}
static bool splitInventoryStack(uint64_t base,uint64_t page,const Touch& touch){
    int index=inventoryIndex(inventoryGrid(page),runtime.capacity,touch);
    if(index<0)return false;

    auto inventory=invoke<uint64_t>(base,0x13b4cd0,runtime.player); // Farmer.Items
    if(!inventory||index>=invoke<int>(base,0x15a7a00,inventory))return true;
    auto item=invoke<uint64_t>(base,0x15a7a20,inventory,index);
    auto held=invoke<uint64_t>(base,0x13b90f0,runtime.player);
    auto source=held?held:item, destination=held?item:0;
    if(!source||menuCall<int>(source,0x140)<=1)return true; // Item.maximumStackSize
    int count=menuCall<int>(source,0x390); // Item.Stack
    if(count<=0)return true;
    int amount=touch.split==StackSplit::Half?std::max(1,count/2):1;
    if(destination){
        if(!menuCall<bool>(destination,0x330,source))return true; // Item.canStackWith
        int previous=menuCall<int>(destination,0x390);
        amount=std::min(amount,menuCall<int>(destination,0x140)-previous);
        if(amount<=0)return true;
        menuCall(destination,0x3a0,previous+amount);
    }else{
        destination=amount==count?source:invoke<uint64_t>(base,0x15b1330,source); // Item.getOne
        if(!destination)return true;
        if(destination!=source)menuCall(destination,0x3a0,amount);
    }
    uint64_t remainder=amount<count?source:0;
    if(remainder)menuCall(remainder,0x3a0,count-amount);
    if(held&&!item)invoke(base,0x15a7a40,inventory,index,destination);
    else if(!held&&!remainder)invoke(base,0x15a7a40,inventory,index,uint64_t(0));
    invoke(base,0x13b9100,runtime.player,held?remainder:destination);
    if(!held)runtime.inventoryOrigin=index;
    return true;
}
static bool dropOnPortrait(uint64_t base,uint64_t page,const Touch& touch){
    if(touch.slot!=0x1b0||!contains(rect(p(page+0x98)),touch.x,touch.y))return false;
    auto held=invoke<uint64_t>(base,0x13b90f0,runtime.player);
    if(!held)return false;
    // Farmer.dropItem uses this eligibility check before making a single-item
    // copy. A backpack drop creates debris from the entire held stack.
    if(menuCall<bool>(held,0x220)){
        auto position=invoke<Point>(base,0x1223310,runtime.player);
        int facing=menuCall<int>(runtime.player,0xc0);
        invoke(base,0x14789d0,held,position,facing,runtime.location,-1,0);
        invoke(base,0x13b9100,runtime.player,uint64_t(0));
    }
    return true;
}
static void detachedInput(uint64_t base,uint64_t menu,int page,int tab,const TouchBatch& touches){
    auto body=journalPage(page)||page==calendarPage?menu:menuPageObject(menu,tab);
    if(!body)return;
    auto source=serial(runtime.target);
    for(const auto& touch:touches){
        if(touch.menu||!touch.slot||touch.serial!=source)continue;
        if(page==0){
            if(bagInput(base,touch))break;
            continue;
        }
        runtime.pointerX=touch.x;runtime.pointerY=touch.y;
        invoke(base,0x1454880,touch.x,touch.y);
        if(page==calendarPage){
            if(touch.slot==0x1b0)invoke(base,0x1722d60,body,touch.x,touch.y); // Billboard.performHoverAction
        }else if(journalPage(page)){
            if(touch.slot==0x1b0)journalClick(base,body,touch);
            else if(touch.slot==0x190||touch.slot==0x1a0)menuCall(body,touch.slot,touch.x,touch.y,1);
        }else if((page==8&&p(body)==base+inventoryType)||(page==5&&p(body)==base+craftingType)){
            menuCall(body,0x220,touch.x,touch.y);
            if(page==8&&(dropOnPortrait(base,body,touch)||
                (touch.split!=StackSplit::None&&splitInventoryStack(base,body,touch))))continue;
            if(touch.slot!=0x220&&!contains(rect(p(body+0x48)),touch.x,touch.y)){
                auto held=page==8?invoke<uint64_t>(base,0x13b90f0,runtime.player):0;
                menuCall(body,touch.slot,touch.x,touch.y,1);
                if(page==8&&invoke<uint64_t>(base,0x13b90f0,runtime.player)!=held){
                    runtime.inventoryOrigin=-1;
                    auto grid=inventoryGrid(body);
                    for(int n=0;n<runtime.capacity;n++)if(contains(rect(gridSlot(grid,n)),touch.x,touch.y)){
                        runtime.inventoryOrigin=n;break;
                    }
                }
            }
        }else if(tab==2){
            // Native list scrolling and hover work without opening a profile modal.
            if(touch.slot==0x210){
                menuCall(body,0x210,touch.scrollDelta);
            }else if(touch.slot==0x1b0&&contains(rect(p(body+0x70)),touch.x,touch.y)){
                menuCall(body,0x210,120);
            }else if(touch.slot==0x1b0&&contains(rect(p(body+0x78)),touch.x,touch.y)){
                menuCall(body,0x210,-120);
            }else if(touch.slot==0x1b0){
                menuCall(body,0x220,touch.x,touch.y);
            }
        }else if(tab==3&&p(body)==base+mapType)invoke(base,0x17e8b50,body,touch.x,touch.y);
        else if(tab==1&&p(body)==base+skillsType)invoke(base,0x1838270,body,touch.x,touch.y);
        if(p(base+activeMenuField))break;
    }
}
static void captureDetachedGeometry(uint64_t base,uint64_t menu,Snapshot& value) {
    value.bounds=bounds(base,menu,0,{});
    value.buttons[2]=rect(p(menu+0x48));
    if(journalPage(value.page)||value.page==calendarPage)return;
    for(int n=0;n<10;n++)value.tabs[n]=rect(element(p(menu+0x80),n));
    if(value.tab==0){
        auto inventoryPage=menuPageObject(menu,0),inventory=inventoryGrid(inventoryPage);
        if(inventory)for(int n=0;n<36;n++)value.slots[n]=rect(gridSlot(inventory,n));
        if(value.page==0){
            auto items=invoke<uint64_t>(base,0x13b4cd0,runtime.player); // Farmer.Items
            int size=items?std::min(runtime.capacity,invoke<int>(base,0x15a7a00,items)):0;
            for(int n=0;n<size;n++){
                auto item=invoke<uint64_t>(base,0x15a7a20,items,n);
                if(item)value.names[n]=dialogueString(menuCall<uint64_t>(item,0x350)); // Item.DisplayName
            }
        }
        if(inventoryPage){
            for(int n=0;n<6;n++)value.equipment[n]=rect(element(p(inventoryPage+0x90),n));
            value.buttons[0]=rect(p(inventoryPage+0xa8));value.buttons[1]=rect(p(inventoryPage+0xa0));
        }
    }
}
static std::array<int,4> clipCrop(const Snapshot& value,int x,int y,int right,int bottom){
    x=std::max(0,x);y=std::max(0,y);
    return {x,y,std::max(0,std::min(right,value.viewportW)-x),
               std::max(0,std::min(bottom,value.viewportH)-y)};
}
static void captureChestGeometry(uint64_t menu,Snapshot& value){
    auto source=p(menu+0xc8),inventory=p(menu+0x88); // ItemGrabMenu and MenuWithInventory grids
    value.chestCapacity=chestCapacity(menu);
    for(int n=0;n<value.chestCapacity;n++)value.chestSlots[n]=rect(gridSlot(source,n));
    for(int n=0;n<36;n++)value.slots[n]=rect(gridSlot(inventory,n));
    value.buttons[0]=rect(p(menu+0x100)); // fill stacks
    value.buttons[2]=rect(p(menu+0x48));  // close

    auto [x,y,w,h]=value.pageBounds;
    int left=x,right=x+w,top=y,bottom=y+h;
    auto include=[&](const std::array<int,4>& part){
        if(part[2]<=0||part[3]<=0)return;
        left=std::min(left,part[0]);top=std::min(top,part[1]);
        right=std::max(right,part[0]+part[2]);bottom=std::max(bottom,part[1]+part[3]);
    };
    for(const auto& part:value.chestSlots)include(part);
    for(const auto& part:value.slots)include(part);
    for(int offset:{0x48,0xa8,0x100,0x108,0x110,0x118})include(rect(p(menu+offset)));
    value.crop=clipCrop(value,left-36,top-56,right+42,bottom+40);
}
static void addStorageTotals(ChestFeedback& feedback,const WorkbenchItems& items,int direction){
    const bool intoBag=feedback.action==ChestAction::Take;
    const int start=intoBag?0:bagSlotCount,end=intoBag?bagSlotCount:int(items.size());
    for(int n=start;n<end;n++)if(items[n].item){
        auto name=displayName(items[n].item);
        auto found=std::find_if(feedback.moved.begin(),feedback.moved.end(),
                                [&](const auto& entry){return entry.first==name;});
        if(found==feedback.moved.end())feedback.moved.emplace_back(std::move(name),direction*items[n].count);
        else found->second+=direction*items[n].count;
    }
}
static int storageSource(uint64_t menu,const Touch& touch){
    if(touch.chestAction!=ChestAction::Store&&touch.chestAction!=ChestAction::Take)return -1;
    const bool take=touch.chestAction==ChestAction::Take;
    const int index=inventoryIndex(p(menu+(take?0xc8:0x88)),take?chestCapacity(menu):runtime.capacity,touch);
    return index<0?-1:index+(take?bagSlotCount:0);
}
static bool storageFull(uint64_t menu,int source,const WorkbenchItems& items){
    if(source<0)return false;
    const bool take=source>=bagSlotCount;
    auto item=items[source].item;
    if(!item)return false;
    int first=take?0:bagSlotCount,count=take?runtime.capacity:chestCapacity(menu);
    if(!count)return false;
    for(int n=first;n<first+count;n++){
        const auto& slot=items[n];
        if(!slot.item||(slot.count<menuCall<int>(slot.item,0x140)&&menuCall<bool>(slot.item,0x330,item)))return false;
    }
    return true;
}
static void chestInput(uint64_t base,uint64_t menu,const TouchBatch& touches){
    auto source=serial(runtime.target);
    if(!source||runtime.targetMenu!=menu||touches.empty())return;
    invoke(base,0x1447280); // PushUIMode
    auto cursor=invoke<uint64_t>(base,0x14547a0);
    for(const auto& touch:touches){
        if(touch.menu!=menu||touch.serial!=source)continue;
        WorkbenchItems before{};
        ChestFeedback result;
        const bool track=touch.chestAction!=ChestAction::None;
        bool full=false;
        if(track){
            if(!runtime.targetAtlas||!touch.contentFrame||touch.contentFrame!=runtime.atlasFrame)continue;
            before=workbenchItems(base,menu);
            const int source=storageSource(menu,touch);
            if(touch.chestAction==ChestAction::Store||touch.chestAction==ChestAction::Take){
                // Two touches may share the same displayed frame. Let each
                // act only on the stack the player actually saw in its slot.
                if(source<0||!before[source].item||!(before[source]==runtime.atlasItems[source]))continue;
            }else if(before!=runtime.atlasItems)continue;
            result.sequence=++chestEventSerial;result.action=touch.chestAction;
            full=storageFull(menu,source,before);
            if(touch.chestAction!=ChestAction::Organize)addStorageTotals(result,before,-1);
        }
        if(touch.chestAction==ChestAction::Organize){
            auto inventory=p(p(menu+0xc8)+0x98);
            if(inventory&&!p(menu+0x68))invoke(base,0x17b7a00,inventory);
        }else{
            invoke(base,0x1454880,touch.x,touch.y);
            menuCall(menu,0x220,touch.x,touch.y);
            if(touch.slot!=0x220)menuCall(menu,touch.slot,touch.x,touch.y,1);
        }
        auto afterMenu=p(base+activeMenuField);
        if(track&&isChestMenu(base,afterMenu)){
            const auto after=workbenchItems(base,afterMenu);
            if(touch.chestAction!=ChestAction::Organize)addStorageTotals(result,after,1);
            result.moved.erase(std::remove_if(result.moved.begin(),result.moved.end(),
                                              [](const auto& entry){return entry.second<=0;}),result.moved.end());
            for(size_t n=0;n<before.size();n++)result.changed[n]=!(before[n]==after[n]);
            const bool sorted=touch.chestAction==ChestAction::Organize&&before!=after;
            result.result=sorted||!result.moved.empty()?ChestResult::Moved:full?ChestResult::Full:ChestResult::Unchanged;
            runtime.feedback=std::move(result);
        }
        if(afterMenu!=menu)break;
    }
    invoke(base,0x1454880,int32_t(cursor),int32_t(cursor>>32));
    invoke(base,0x14475c0); // PopUIMode
}
static std::array<int,4> tooltipMenuCrop(const Snapshot& value) {
    auto [x,y,width,height]=value.tab==0?value.bounds:value.pageBounds;
    if(width<=0||height<=0)return {};
    int right=x+width,bottom=y+height;
    if(value.tab==0){
        auto include=[&](const std::array<int,4>& part){
            if(part[2]<=0||part[3]<=0)return;
            x=std::min(x,part[0]);y=std::min(y,part[1]);
            right=std::max(right,part[0]+part[2]);bottom=std::max(bottom,part[1]+part[3]);
        };
        for(const auto& part:value.tabs)include(part);
        for(const auto& part:value.buttons)include(part);
        x-=8;y-=8;right+=8;bottom+=8;
    }else{
        x-=24;y-=64;right+=80;bottom+=32;
    }
    return clipCrop(value,x,y,right,bottom);
}
struct TooltipBounds {
    void* area=nullptr;
    TooltipBounds(uint64_t base,const std::array<int,4>& crop) {
        // drawHoverText can add 25 px to the measured width after placing
        // the box. Keep that allowance as well as room for its shadow.
        constexpr int shadow=16, right=shadow+25;
        auto state=reinterpret_cast<uint8_t*>(base+0xba13fc0);
        if(crop[2]<=shadow+right||crop[3]<=2*shadow||std::memcmp(state,"DMTIP01",8))return;
        area=state+16;
        const std::array<int,4> bounds{crop[0]+shadow,crop[1]+shadow,
                                       crop[2]-shadow-right,crop[3]-2*shadow};
        std::memcpy(area,bounds.data(),sizeof bounds);
    }
    ~TooltipBounds(){if(area)std::memset(area,0,4*sizeof(int));}
};
struct SpriteBatchState {
    uint64_t mode=0,blend=0,sampler=0,depth=0,raster=0,effect=0;
    alignas(16) std::array<uint8_t,68> transform{};
    explicit SpriteBatchState(uint64_t batch)
        :mode(i(batch+0x48)),blend(p(batch+0x50)),sampler(p(batch+0x58)),
         depth(p(batch+0x60)),raster(p(batch+0x68)),effect(p(batch+0x70)){
        std::memcpy(transform.data(),reinterpret_cast<const void*>(batch+0x98),transform.size());
    }
    void begin(uint64_t base,uint64_t batch)const{
        invoke(base,0xc0820,batch,mode,blend,sampler,depth,raster,effect,transform.data());
    }
};
static void drawMainMenu(uint64_t menu,uint64_t batch){
    if(drawScope.menu==menu&&drawScope.batch==batch){drawScope.routed=true;return;}
    const auto base=baseAddress.load(std::memory_order_acquire);
    const auto [active,expectedBatch,device,ui,width,height]=mainMenuScope;
    const auto binding=active==menu?p(device+0x118):0;
    if(active!=menu||batch!=expectedBatch||!get<uint8_t>(batch+0x78)||
       i(device+0x110)!=1||!binding||p(p(binding+0x10))!=ui){
        invoke(base,0x17984b0,menu,batch);return;
    }
    const int tab=i(menu+0x68);
    auto area=bounds(base,menu,tab,{});
    if(tab!=3){
        auto body=menuPageObject(menu,tab);
        if(body){
            auto [x,y,w,h]=area;
            area[2]=std::max(w,i(body+0x30));
            area[3]=std::max(h,i(body+0x34));
            auto include=[&](const std::array<int,4>& hit){
                if(hit[2]<=0||hit[3]<=0)return;
                area[2]=std::max(x+area[2],hit[0]+hit[2])-std::min(x,hit[0]);
                area[3]=std::max(y+area[3],hit[1]+hit[3])-std::min(y,hit[1]);
                area[0]=x=std::min(x,hit[0]);area[1]=y=std::min(y,hit[1]);
            };
            include(rect(p(menu+0x48))); // close
            if(tab==0&&p(body)==base+inventoryType){
                include(rect(p(body+0xa0)));include(rect(p(body+0xa8))); // trash and organize
            }else if(tab==7&&p(body)==base+collectionsType){
                // The collections rail is outside the GameMenu rectangle.
                // The paper and tab sprites have 16 px of combined transparent
                // padding at their join. Align their visible edges before zoom.
                constexpr int joinInset=16;
                const int paperLeft=i(menu+0x28);
                auto tabs=p(body+0x80);
                auto keys=p(tabs?tabs+0x20:0),values=p(tabs?tabs+0x28:0);
                auto keyData=p(keys?keys+0x10:0),data=p(values?values+0x10:0);
                const int count=std::clamp(i(tabs?tabs+0x40:0),0,8);
                auto lengths=[&](uint64_t array){return i(p(array?array+0x20:0));};
                for(int n=0;keyData&&data&&n<count&&n<lengths(keys)&&n<lengths(values);n++){
                    auto component=p(data+8*n);
                    auto hit=rect(component);
                    if(hit[2]>0&&hit[3]>0){
                        hit[0]=paperLeft+joinInset-hit[2]+(i(keyData+4*n)==i(body+0x88)?i(base+0xc95e688):0);
                        std::memcpy(reinterpret_cast<void*>(component+0x10),&hit[0],sizeof(int));
                        hit[0]-=8;hit[1]-=4;hit[2]+=20;hit[3]+=8;
                        include(hit);
                    }
                }
                include(rect(p(body+0x70))); // previous page
                include(rect(p(body+0x78))); // next page
                for(int n=0;n<10;n++)include(rect(element(p(menu+0x80),n)));
            }else area[2]+=72;
        }
    }
    const auto [x,y,w,h]=area;
    constexpr float margin=20;
    const float scale=w>0&&h>0?std::min({2.0f,(width-2*margin)/w,(height-2*margin)/h}):1.0f;
    if(scale<=1.0f){invoke(base,0x17984b0,menu,batch);return;}
    if(runtime.zoomTarget&&(runtime.zoomWidth!=width||runtime.zoomHeight!=height))releaseZoom(base);
    if(!runtime.zoomTarget){
        runtime.zoomWidth=width;runtime.zoomHeight=height;
        runtime.zoomTarget=invoke<uint64_t>(base,0xbc320,uint64_t(0),device,uint64_t(width),uint64_t(height),
            uint64_t(0),uint64_t(0),uint64_t(0),uint64_t(0),uint64_t(1));
        if(runtime.zoomTarget)runtime.zoomRoot=invoke<uint32_t>(base,0x27c700,runtime.zoomTarget);
    }
    if(!runtime.zoomTarget){invoke(base,0x17984b0,menu,batch);return;}
    // GameMenu switches SpriteBatch modes internally. Capture its complete
    // draw in its own preserved target, then zoom that layer alone.
    const SpriteBatchState original(batch);
    invoke(base,0xc0c80,batch);
    invoke(base,0xb2200,device,runtime.zoomTarget);
    invoke(base,0xb0f20,device,uint32_t(0));
    original.begin(base,batch);
    const int left=std::lround(width/2.0f-(x+w/2.0f)*scale);
    const int top=std::lround(height/2.0f-(y+h/2.0f)*scale);
    menuProjection={menu,width,height,left,top,tab,scale,area};
    {
        const TooltipBounds tooltip(base,{int(-left/scale),int(-top/scale),int(width/scale),int(height/scale)});
        invoke(base,0x17984b0,menu,batch);
    }
    invoke(base,0xc0c80,batch);
    invoke(base,0xb2200,device,ui); // the game's UIScreen uses PreserveContents
    auto composite=original;
    composite.sampler=p(p(base+0xba7a980)); // PointClamp
    composite.begin(base,batch);
    auto pair=[](int a,int b){return uint64_t(uint32_t(a))|(uint64_t(uint32_t(b))<<32);};
    invoke(base,0xc1a80,batch,runtime.zoomTarget,pair(left,top),
           pair(std::lround(width*scale),std::lround(height*scale)),uint32_t(0xffffffff));
    invoke(base,0xc0c80,batch);
    original.begin(base,batch);
}
static void renderMapPortrait(uint64_t base,uint64_t device,uint64_t batch,uint64_t oldTarget,uint64_t location){
    Snapshot value;
    value.page=mapPage;value.viewportW=runtime.width;value.viewportH=runtime.height;
    sampleMap(base,location,value);
    if(!runtime.mapPortraitDrawn){
        auto renderer=invoke<uint64_t>(base,0x13b9700,runtime.player); // Farmer.FarmerRenderer
        if(renderer){
            invoke(base,0x1447280); // PushUIMode
            invoke(base,0xb2200,device,runtime.target);
            invoke(base,0xb0f20,device,uint32_t(0)); // transparent Clear
            alignas(16)std::array<uint8_t,80> noTransform{};
            auto pointClamp=p(p(base+0xba7a980));
            invoke(base,0xc0820,batch,uint64_t(0),uint64_t(0),pointClamp,uint64_t(0),uint64_t(0),uint64_t(0),noTransform.data());
            // FarmerRenderer.drawMiniPortrat, with the same scale and facing as MapPage.
            invoke(base,0x13fa590,renderer,batch,Point{8,8},0.01f,4.0f,2,runtime.player,1.0f);
            invoke(base,0xc0c80,batch);
            invoke(base,0x14475c0); // PopUIMode
            invoke(base,0xb2200,device,oldTarget);
            runtime.mapPortraitDrawn=true;
        }
    }
    if(runtime.mapPortraitDrawn)value.serial=serial(runtime.target);
    value.frames=++runtime.frames;
    {std::lock_guard<std::mutex> lock(snapshotMutex);latest=std::move(value);}
}
static void render(uint64_t base,uint64_t device,uint64_t batch,uint64_t options,uint64_t oldTarget,
                   uint64_t activeMenu,uint64_t location,int page,int tab,MenuRoute route,
                   const TouchBatch& touches,bool newTarget) {
    if(!activeMenu&&page==mapPage){
        renderMapPortrait(base,device,batch,oldTarget,location);return;
    }
    invoke(base,0x1447280); // PushUIMode
    uint64_t menu=activeMenu;
    if(!menu&&journalPage(page))menu=createJournal(base);
    else if(!menu&&page==calendarPage)menu=createCalendar(base);
    else if(!menu){
        createPassiveMenu(base,location);
        menu=runtime.menu;
        // This detached menu has no controller focus. Switch its private tab
        // directly so changeTab cannot play audio or snap the world's cursor.
        std::memcpy(reinterpret_cast<void*>(menu+0x68),&tab,sizeof tab);
    }
    auto cursor=invoke<uint64_t>(base,0x14547a0);
    uint64_t worldItem=0;
    bool fullBag=!activeMenu&&page==8;
    if(fullBag){
        worldItem=invoke<uint64_t>(base,0x13b90f0,runtime.player);
        if(worldItem!=runtime.inventoryHeld)invoke(base,0x13b9100,runtime.player,runtime.inventoryHeld);
    }
    if(!activeMenu)detachedInput(base,menu,page,tab,touches);
    if(!activeMenu&&runtime.pointerX>=0)invoke(base,0x1454880,runtime.pointerX,runtime.pointerY);
    Snapshot value;
    value.viewportW=runtime.width;value.viewportH=runtime.height;
    value.activeMenu=activeMenu;value.page=page;value.tab=tab;value.route=route;
    value.atlas=runtime.targetAtlas;
    if(route==Dialogue)value.dialogue=dialogueContent(base,menu);
    if(route==Calendar){
        sampleCalendar(base,menu,value);
        // The stock board draws the cursor as well. Keep it outside this
        // capture; the original cursor is restored after rendering.
        invoke(base,0x1454880,0,0);
    }
    if(value.atlas){
        value.items=workbenchItems(base,activeMenu);
        const auto event=route==Chest?runtime.feedback.sequence:runtime.bagFeedback.sequence;
        if(!newTarget&&runtime.atlasItems==value.items&&runtime.atlasEvent==event){
            invoke(base,0x14475c0); // PopUIMode
            return;
        }
        runtime.atlasItems=value.items;runtime.atlasEvent=event;
        value.feedback=runtime.feedback;
        if(page==0){
            value.bagFeedback=runtime.bagFeedback;
            for(int n=0;n<runtime.capacity;n++){
                const auto& to=value.items[n];
                if(!to.item||to.count>=menuCall<int>(to.item,0x140))continue;
                for(int m=0;m<runtime.capacity;m++)if(canMerge(to,value.items[m])){
                    value.mergeable[n]=true;break;
                }
            }
        }
    }
    const bool tooltipPage=!activeMenu&&(tab==0||tab==4||page==calendarPage);
    if(tooltipPage){
        value.pageBounds=bounds(base,menu,tab,route);
        captureDetachedGeometry(base,menu,value);
        if(route==Calendar){
            auto [x,y,w,h]=value.pageBounds;
            const auto close=rect(p(menu+0x48));
            const int right=close[2]>0&&close[0]>x+w*9/10?std::min(x+w,close[0]):x+w;
            value.crop=clipCrop(value,x,y,right,y+h);
        }else value.crop=tooltipMenuCrop(value);
    }
    invoke(base,0xb2200,device,runtime.target); // GraphicsDevice.SetRenderTarget
    invoke(base,0xb0f20,device,uint32_t(0)); // transparent Clear
    alignas(16)std::array<uint8_t,80> noTransform{};
    auto pointClamp=p(p(base+0xba7a980));
    invoke(base,0xc0820,batch,uint64_t(0),uint64_t(0),pointClamp,uint64_t(0),uint64_t(0),uint64_t(0),noTransform.data());
    // Options.showClearBackgrounds (+0x29, verified reflection metadata) skips
    // the original fullscreen dimmer on the companion's transparent target.
    uint8_t clearBackground=get<uint8_t>(options+0x29),clear=1;
    std::memcpy(reinterpret_cast<void*>(options+0x29),&clear,1);
    {
        // The build's tooltip calls consult this rectangle during companion draw.
        // The GraphicsDevice viewport and original sprite coordinates stay intact.
        const TooltipBounds tooltip(base,value.crop);
        if(value.atlas){
            // Item.drawInMenu with StackDrawType.Hide keeps each sprite native.
            // The compact view owns stack labels, quality markers and focus.
            for(size_t n=0;n<value.items.size();n++)if(value.items[n].item){
                Point position{float(n%atlasColumns*atlasCell),float(n/atlasColumns*atlasCell)};
                invoke(base,0x15afc60,value.items[n].item,batch,position,0.9f,1.0f,0.9f,0);
            }
        }else switch(route){
            case Dialogue:drawDialoguePortrait(base,menu,batch,options,value);break;
            case Journal:invoke(base,0x1813e70,menu,batch);break;
            case Calendar:invoke(base,0x1723230,menu,batch);break;
            case Fishing:invoke(base,0x1729c40,menu,batch);break;
            case Chest:invoke(base,0x17ba310,menu,batch);break;
            default:invoke(base,0x17984b0,menu,batch);break;
        }
    }
    std::memcpy(reinterpret_cast<void*>(options+0x29),&clearBackground,1);
    invoke(base,0xc0c80,batch); // SpriteBatch.End
    if(fullBag){
        auto held=invoke<uint64_t>(base,0x13b90f0,runtime.player);
        keepInventoryItem(base,held);
        if(worldItem!=held)invoke(base,0x13b9100,runtime.player,worldItem);
    }
    if(invoke<uint64_t>(base,0x14547a0)!=cursor)
        invoke(base,0x1454880,int32_t(cursor),int32_t(cursor>>32));
    invoke(base,0x14475c0); // PopUIMode
    invoke(base,0xb2200,device,oldTarget);
    value.frames=++runtime.frames;
    if(value.atlas)runtime.atlasFrame=value.frames;
    value.serial=serial(runtime.target);
    if(!tooltipPage){
        value.pageBounds=bounds(base,menu,tab,route);
        if(!activeMenu)captureDetachedGeometry(base,menu,value);
    }
    if(route==Fishing){
        auto [x,y,w,h]=value.pageBounds;
        value.crop=clipCrop(value,x,y,x+w,y+h);
    }
    if(route==Calendar)value.calendarDetail=dialogueString(p(menu+0x88));
    if(route==Chest){
        captureChestGeometry(menu,value);
        if(value.atlas){
            for(int n=0;n<runtime.capacity;n++)value.names[n]=displayName(value.items[n].item);
            for(int n=0;n<value.chestCapacity;n++)value.chestNames[n]=displayName(value.items[bagSlotCount+n].item);
        }
    }
    {std::lock_guard<std::mutex> lock(snapshotMutex);latest=std::move(value);}
}
static void drawWithMainMenu(void (*original)(uint64_t,uint64_t),uint64_t game,uint64_t time,
                             uint64_t menu,uint64_t batch,uint64_t device,uint64_t ui,int width,int height){
    mainMenuScope={menu,batch,device,ui,width,height};
    original(game,time);
    mainMenuScope={};
}
static void draw(uint64_t game,uint64_t time) {
    if(mtl_companion_ui_fade)mtl_companion_ui_fade(0);
    menuProjection={};
    struct PublishProjection {
        ~PublishProjection(){mainMenuTouchActive.store(menuProjection.menu!=0,std::memory_order_release);}
    } publishProjection;
    auto original=reinterpret_cast<void(*)(uint64_t,uint64_t)>(originalDraw.load(std::memory_order_acquire));
    uint64_t base=baseAddress.load(std::memory_order_acquire),player=p(base+0xc95bb50);
    auto location=p(game+0x30);
    bool playing=player&&i(base+0xc95c0d8)==3;
    bool panel=playing&&contextActive.load(std::memory_order_acquire);
    bool zoom=playing&&mainMenuZoomEnabled.load(std::memory_order_acquire);
    if(!panel&&(runtime.menu||runtime.journal||runtime.calendar||runtime.target)){
        settleItems(base,location);release(base);
    }
    auto activeMenu=p(base+activeMenuField);
    if(!panel&&(!zoom||p(activeMenu)!=base+gameMenuType)){
        if(runtime.zoomTarget)releaseZoom(base);
        original(game,time);return;
    }
    auto ui=p(game+0xd8),batch=p(base+0xc95ba88),options=p(game+0x90);
    if(!ui||!batch||!options||p(options)!=base+0xc811818){original(game,time);return;}
    auto device=invoke<uint64_t>(base,0x15899c0,game);
    int width=i(ui+0x58),height=i(ui+0x5c);
    if(!device||width<1||width>4096||height<1||height>2160){original(game,time);return;}
    if(!panel){drawWithMainMenu(original,game,time,activeMenu,batch,device,ui,width,height);return;}
    int capacity=net(player,0x570);
    if(capacity<12||capacity>36||capacity%12){original(game,time);return;}
    if(runtime.player!=player||runtime.width!=width||runtime.height!=height||runtime.capacity!=capacity){
        settleItems(base,location);release(base);runtime.player=player;runtime.width=width;runtime.height=height;runtime.capacity=capacity;
    }
    TouchBatch touches;
    {std::lock_guard<std::mutex> lock(snapshotMutex);
        if(!pendingTouches.empty()){touches=pendingTouches;pendingTouches.clear();}
    }
    activeMenu=p(base+activeMenuField);
    int page=requestedPage.load(std::memory_order_acquire);
    bool contextChanged=runtime.page!=page||runtime.location!=location;
    bool dayEnded=i(base+0xc95beb8)>=2600;
    if(activeMenu||contextChanged||dayEnded)
        settleItems(base,location);
    if(page==socialPage&&(contextChanged||activeMenu)&&runtime.menu){
        releaseMenu(base);runtime.notebookSample={};
    }
    if(runtime.page!=page){
        if(runtime.journal)releaseJournal(base);
        if(runtime.calendar)releaseCalendar(base);
        if(page==socialPage||page==quickCraftPage)releaseMenu(base);
        runtime.recipeMenu=0;runtime.craftResult=0;runtime.craftedIndex=-1;
        runtime.bagFeedback={};
        runtime.notebookSample={};
        runtime.pointerX=-1;runtime.page=page;
    }
    if(page==calendarPage){
        int date=(i(base+0xc95beb4)*4+i(base+0xc95be28))*28+i(base+0xc95beb0);
        if(runtime.calendarDate!=date||runtime.location!=location){
            // Billboard uses the location's temporary content manager. The
            // old board's texture can be disposed when the farmer warps.
            releaseCalendar(base);
            releaseTarget(base);
            runtime.calendarDate=date;
            runtime.pointerX=-1;
            runtime.notebookSample={};
        }
    }
    runtime.location=location;
    unsigned allowed=routes.load(std::memory_order_acquire);
    if(activeMenu&&(allowed&Dialogue)&&p(activeMenu)==base+dialogueType){
        auto source=serial(runtime.target);
        for(const auto& touch:touches)if(touch.menu==activeMenu&&source&&touch.serial==source){
            if(!touch.dialogueToken)continue;
            auto content=dialogueContent(base,activeMenu);
            if(touch.dialogueToken!=content.token)continue;
            tapDialogue(base,activeMenu,touch.x,touch.y,content);
            break;
        }
    }
    if(contextChanged||dayEnded)touches.clear();
    activeMenu=p(base+activeMenuField);
    uint64_t type=activeMenu?p(activeMenu)-base:0;
    MenuRoute route=type==dialogueType?Dialogue:type==gameMenuType?GameMenu:type==journalType?Journal:
                    type==fishingType?Fishing:MenuRoute{};
    if(type==itemGrabType&&isChestMenu(base,activeMenu))route=Chest;
    if(!(allowed&route))route={};
    if(type!=gameMenuType||route)releaseZoom(base);
    if(route!=Chest&&runtime.chestContext){
        runtime.chestContext=0;runtime.feedback={};
    }
    if(activeMenu&&runtime.craftResult){
        runtime.recipeMenu=0;runtime.craftResult=0;runtime.craftedIndex=-1;
    }
    if(!activeMenu&&notebookPage(page)&&page!=calendarPage){
        if(runtime.target)releaseTarget(base);
        original(game,time);
        if(!p(base+activeMenuField)&&drawRequested.exchange(false,std::memory_order_acq_rel))
            sampleNotebook(base,location,page);
        return;
    }
    if(!activeMenu&&page==quickCraftPage){
        if(runtime.target)releaseTarget(base);
        original(game,time);
        if(!p(base+activeMenuField)&&(drawRequested.exchange(false,std::memory_order_acq_rel)||!touches.empty()))
            sampleRecipeBook(base,location,touches);
        return;
    }
    if(route==Chest){
        auto context=p(activeMenu+0x138);
        if(runtime.chestContext!=context){runtime.chestContext=context;runtime.feedback={};}
        chestInput(base,activeMenu,touches);
        // Some native transfers rebuild ItemGrabMenu. Route the replacement
        // in the same frame so it cannot flash above the companion.
        activeMenu=p(base+activeMenuField);
        if(!isChestMenu(base,activeMenu)){original(game,time);return;}
        page=chestPage;
    }
    int tab=activeMenu?(route==GameMenu?i(activeMenu+0x68):-1):detachedTab(page);
    if(activeMenu&&runtime.target&&runtime.targetPage==mapPage)releaseTarget(base);
    if((activeMenu&&!route)||(!activeMenu&&!detachedPage(page))){
        if(zoom&&type==gameMenuType)drawWithMainMenu(original,game,time,activeMenu,batch,device,ui,width,height);
        else original(game,time);
        return;
    }
    if(!activeMenu&&journalPage(page))route=Journal;
    if(!activeMenu&&page==calendarPage)route=Calendar;
    // The original MapPage constructor snapshots the farmer's named location.
    // Recreate the detached menu when the player crosses into another area.
    if(!activeMenu&&tab==3&&runtime.menu&&runtime.menuLocation!=location){
        releaseMenu(base);releaseTarget(base);
    }
    // Give each source its own serial so an in-flight readback cannot pair
    // new pixels with the previous page's geometry.
    bool atlas=(!activeMenu&&page==0)||(route==Chest&&!chestFullView.load(std::memory_order_acquire));
    bool mapPortrait=!activeMenu&&page==mapPage;
    if(runtime.target&&(runtime.targetMenu!=activeMenu||runtime.targetTab!=tab||runtime.targetPage!=page||
                        runtime.targetAtlas!=atlas))releaseTarget(base);
    bool newTarget=!runtime.target;
    if(newTarget){
        const int targetWidth=atlas?atlasColumns*atlasCell:mapPortrait?mapPortraitSize:route==Dialogue?256:width;
        const int atlasSlots=route==Chest?bagSlotCount+chestSlotLimit:bagSlotCount;
        const int targetHeight=atlas?atlasSlots/atlasColumns*atlasCell:mapPortrait?mapPortraitSize:route==Dialogue?256:height;
        runtime.target=invoke<uint64_t>(base,0xbc320,uint64_t(0),device,uint64_t(targetWidth),uint64_t(targetHeight),uint64_t(0),uint64_t(0),uint64_t(0),uint64_t(0),uint64_t(1));
        if(!runtime.target){original(game,time);return;}
        runtime.targetRoot=invoke<uint32_t>(base,0x27c700,runtime.target);
        runtime.targetMenu=activeMenu;runtime.targetTab=tab;runtime.targetPage=page;
        runtime.targetAtlas=atlas;
    }
    // Skip only the verified active menu's original draw call. World, HUD,
    // update, modal rules and controller input continue on the original path.
    drawScope={activeMenu,batch,false};
    original(game,time);
    bool routed=drawScope.routed;
    drawScope={};
    if((activeMenu&&!routed)||p(base+activeMenuField)!=activeMenu)return;
    if(route==Calendar&&!newTarget)return;
    if(!drawRequested.exchange(false,std::memory_order_acq_rel)&&!newTarget&&touches.empty())return;
    // A live batch or MRT belongs to another draw scope.
    int targets=i(device+0x110);
    if(get<uint8_t>(batch+0x78)||targets>1)return;
    uint64_t oldTarget=0;
    if(targets==1){auto bindings=p(device+0x118);oldTarget=bindings?p(p(bindings+0x10)):0;if(!oldTarget)return;}
    render(base,device,batch,options,oldTarget,activeMenu,location,page,tab,route,touches,newTarget);
}
static Snapshot snapshot(){std::lock_guard<std::mutex> lock(snapshotMutex);return latest;}
static bool touch(Touch value){
    std::lock_guard<std::mutex> lock(snapshotMutex);
    if(!value.slot){pendingTouches.clear();return true;}
    if(value.dialogueToken)for(const auto& queued:pendingTouches)
        if(queued.menu==value.menu&&queued.dialogueToken==value.dialogueToken)return true;
    if(pendingTouches.count==pendingTouches.values.size())return false;
    pendingTouches.values[pendingTouches.count++]=value;return true;
}
}
