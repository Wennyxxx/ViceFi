// iFruitDeck Home: private VISE 0.5.2 or existing VISE 0.6.2 GameUI.
// Only the registered script tick touches GameUI. No Luau, OS input or HUD overlay.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <vise.h>
#include <vise/game_ui.hpp>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <initializer_list>

namespace {
using u32=uint32_t;
struct Tile { char id[33],label[81],icon[12]; };
struct Catalog {u32 bytes,revision,count; Tile tiles[6];};
static_assert(sizeof(Catalog)==768 && sizeof(Tile)==126);
using DeckFn=int(WINAPI*)(u32,u32,u32,Catalog*);
using Query=int(VISE_CALL*)(void*,u32);
enum { Read, Acquire, Launch, Hide, Release, State, Choice, WebActive,
       QueueChoice, CancelChoice, ArmChoice, InvalidateSelection, WebBack, WebRoute, SetGrid, GridLaunch, GridActive, StagePicture, EndPicture,
       BackLatch, BrowserPadActive, GridPending, HomeStatus, HostMenu, RenderMenu, MaskStatus };
const vise_host_api_v1* host=nullptr;
vise_handle_t tick{};
DeckFn deck=nullptr;
Query query=nullptr;
vise_gameui_api_v1 ui{};
struct Holder {u32 id;uint64_t image;};
struct Picture {char key[12];uint64_t handle;};
Picture images[18]{};
Holder entries[6]{};
Catalog current{};
bool leased=false,retiring=false,disabled=false;
int waitTicks=0;
u32 stalled=0;
enum class Stage { Initial, WaitingForCore, WaitingForDeck, WaitingForCatalog, WaitingForTable, WaitingForHome, Active, Unavailable };
Stage stage=Stage::Initial;
bool trace=false;
// VISE 0.6.2: public ViceHook script ABI (sdk/compat/vicehook/main.h).
// This is a local adapter for the four services used by Home. Never
// register as a second core, edit the shared host or call it from render.
namespace shared {
using Register=void(*)(HMODULE,void(*)());
using Pixels=int(WINAPI*)(u32,u32,uint8_t*,size_t);
Pixels pixels=nullptr;
void (*wait)(DWORD)=nullptr;
void (*begin)(uint64_t)=nullptr;
void (*push)(uint64_t)=nullptr;
uint64_t* (*call)()=nullptr;
BOOL (*exists)(uint64_t)=nullptr;
vise_host_api_v1 services{};
bool active=false;
uint8_t rgba[256*256*4];
struct Native {const char* name;uint64_t id;};
// Published build 1.0.2.1 action helpers. Check existence at startup.
constexpr Native actions[]={
    {"PAD::DISABLE_CONTROL_ACTION",0xF863094301664992ULL},
    {"PAD::IS_CONTROL_PRESSED",0x6A8DA5B50C5DE432ULL},
    {"PAD::IS_CONTROL_JUST_RELEASED",0x62C7BE19AF06BFDAULL},
    {"MISC::GET_GAME_TIMER",0x582C0998B0981713ULL}
};
vise_status_t VISE_CALL resolve(void*,vise_str_view_t name,uint64_t* out){
    for(auto& a:actions)if(name.len==strlen(a.name)&&!memcmp(a.name,name.data,name.len)){
        if(!exists(a.id))return VISE_ERR_NOT_FOUND;
        *out=a.id;return VISE_OK;
    }
    return VISE_ERR_NOT_FOUND;
}
vise_status_t VISE_CALL invoke(void*,uint64_t id,vise_native_ctx_v1* v){
    if(!v||!id||v->arg_count>3)return VISE_ERR_INVALID_ARG;
    begin(id);
    for(u32 i=0;i<v->arg_count;i++)push(v->args[i]);
    auto result=call();
    if(!result)return VISE_ERR_UNAVAILABLE;
    v->returns[0]=result[0];v->return_count=1;return VISE_OK;
}
// Public vise-menu extension ABI 1.1 prefix. Read only the open flag;
// do not register bindings or infer the menu from physical hotkeys.
struct MenuApi {
    u32 size;uint16_t major,minor;
    void (VISE_CALL* registration[6])();
    int32_t (VISE_CALL* is_menu_open)();
};
using MenuGet=const MenuApi* (VISE_CALL*)();
vise_status_t VISE_CALL menu(void*,int32_t* open){
    *open=0;
    HMODULE mod=nullptr;
    if(!GetModuleHandleExW(0,L"vise-menu.asi",&mod))return VISE_OK;
    auto get=reinterpret_cast<MenuGet>(GetProcAddress(mod,"vise_menu_get_ext_v1"));
    const auto* ext=get?get():nullptr;
    const bool ready=ext&&ext->major==1&&ext->minor>=1&&ext->size>=sizeof(MenuApi)&&ext->is_menu_open;
    if(ready)*open=ext->is_menu_open()!=0;
    FreeLibrary(mod); // balance this query's reference; no cached plugin pointers
    return ready?VISE_OK:VISE_ERR_UNAVAILABLE;
}
void VISE_CALL log(void*,vise_log_level_t,vise_str_view_t text){
    if(!text.data||text.len>240)return;
    char line[256];snprintf(line,sizeof(line),"%.*s\n",int(text.len),text.data);
    OutputDebugStringA(line);
}
template<class T>bool get(HMODULE module,const char* name,T& fn){
    fn=reinterpret_cast<T>(GetProcAddress(module,name));return fn!=nullptr;
}
}

void say(const char* s){host->log(host->ctx,VISE_LOG_INFO,{s,strlen(s)});}
void phase(Stage v,const char* line){
    if(stage!=v){stage=v;say(line);}
}
bool valid(const vise_gameui_api_v1& g){
    if(g.version!=VISE_GAMEUI_API_VERSION || !g.available ||
       g.size<offsetof(vise_gameui_api_v1,phone_app_poll)+sizeof(g.phone_app_poll) ||
       !g.status || !g.phone_app_add || !g.phone_app_remove || !g.phone_app_poll ||
       !g.picture_load || !g.picture_release || !g.phone_is_open)return false;
    if(shared::active && (g.size<offsetof(vise_gameui_api_v1,picture_rgba)+sizeof(g.picture_rgba)||!g.picture_rgba))return false;
    const char* status=nullptr;
    if(g.status(g.ctx,&status)!=VISE_OK || !status)return false;
    auto* p=strstr(status,"phone_app_events=ready");
    if(!p||(p!=status && !strchr(";, \r\n\t",p[-1])))return false;
    const char next=p[strlen("phone_app_events=ready")];
    return !next||strchr(";, \r\n\t",next);
}
bool done(vise_status_t rc){return rc==VISE_OK||rc==VISE_ERR_NOT_FOUND;}
void collect(){
    for(auto &image:images){
        if(!image.handle)continue;
        bool used=false;
        for(auto &e:entries)if(e.id&&e.image==image.handle)used=true;
        if(!used&&done(ui.picture_release(ui.ctx,image.handle)))image={};
    }
}
bool release_all(){
    // Retry a busy picture later, never release before the tile referencing it.
    bool clear=true;
    for(int k=5;k>=0;k--){
        auto &e=entries[k];
        if(e.id && done(ui.phone_app_remove(ui.ctx,e.id)))e.id=0;
        clear&=!e.id;
    }
    // Even a later tile may reference the first tile's symbol. Do not release
    // any pictures while a removal still needs another script tick.
    if(!clear)return false;
    collect();
    for(auto &image:images)if(image.handle)return false;
    if(clear){
        if(leased)deck(Release,0,0,nullptr);
        leased=false; retiring=false; current={};
        say("iFruitDeck: native entries released");
    }
    return clear;
}
void retire(bool stop){
    if(stop&&deck)deck(HomeStatus,0,13,nullptr);
    disabled=stop;retiring=true;waitTicks=0;
    if(leased)deck(Hide,0,0,nullptr);
    if(!release_all())waitTicks=15;
}
uint64_t picture(const Catalog& c,u32 i){
    const auto &t=c.tiles[i];
    Picture* free=nullptr;
    for(auto &item:images){
        if(item.handle&&!strcmp(item.key,t.icon))return item.handle;
        if(!item.handle)free=&item;
    }
    if(!free)return 0;
    char path[96],name[80];
    if(shared::active){
        if(!shared::pixels(c.revision,i,shared::rgba,sizeof(shared::rgba)))return 0;
        snprintf(name,sizeof(name),"ifruitdeck.v3.image.%s",t.icon);
        uint64_t image=0;
        if(ui.picture_rgba(ui.ctx,name,256,256,shared::rgba,sizeof(shared::rgba),&image)!=VISE_OK||!image)return 0;
        memcpy(free->key,t.icon,sizeof(t.icon));free->handle=image;
        return image;
    }
    bool generated=strlen(t.icon)==11;
    if(generated){
        if(!deck(StagePicture,c.revision,i,nullptr))return 0;
        snprintf(path,sizeof(path),"ifruitdeck/ifd-%lu-%u-%u.png",GetCurrentProcessId(),c.revision,i);
    }else{
        if(strcmp(t.icon,"globe")&&strcmp(t.icon,"play")&&strcmp(t.icon,"note")&&strcmp(t.icon,"paper")&&strcmp(t.icon,"letter"))return 0;
        snprintf(path,sizeof(path),"ifruitdeck/%s.png",t.icon);
    }
    snprintf(name,sizeof(name),"ifruitdeck.v2.image.%s",t.icon);
    uint64_t image=0;
    auto rc=ui.picture_load(ui.ctx,path,name,&image);
    if(generated)deck(EndPicture,c.revision,i,nullptr);
    if(rc!=VISE_OK||!image)return 0;
    memcpy(free->key,t.icon,sizeof(t.icon));free->handle=image;
    return image;
}
bool queued=false, deferred=false;
bool add(const Catalog& c,u32 i,uint64_t image,u32 slot,bool visible){
    const auto &t=c.tiles[i];
    if(!image||!t.id[0]||!t.label[0]||t.id[32]||t.label[80]||t.icon[11]||slot>=6)return false;
    char name[80];snprintf(name,sizeof(name),"ifruitdeck.v2.tile.%s",t.id);
    u32 id=0;
    auto rc=ui.phone_app_add(ui.ctx,name,t.label,image,&id);
    if(!id||(rc!=VISE_OK&&rc!=VISE_ERR_UNAVAILABLE))return false;
    for(u32 j=0;j<current.count;j++)if(entries[j].id==id)return false;
    if(visible&&rc==VISE_ERR_UNAVAILABLE)queued=true;
    entries[slot]={id,image};
    current.tiles[slot]=t;
    if(slot==current.count)++current.count;
    return true;
}
u32 locate(const Catalog& c,const char* key){
    for(u32 i=0;i<c.count;i++)if(!strcmp(c.tiles[i].id,key))return i;
    return c.count;
}
void forget(u32 slot){
    for(u32 j=slot+1;j<current.count;++j){
        entries[j-1]=entries[j];current.tiles[j-1]=current.tiles[j];
    }
    entries[--current.count]={};current.tiles[current.count]={};
}
// Only the game's semantic Accept and Back actions. No key polling or remapping.
// A native event for any owned tile always wins over this delayed check.
struct MenuChoice {
    uint64_t action=0, deadline=0;
    u32 pending=0, generation=0;
    bool tried=false, down=true, queued=false;
    void cancel(){
        if(queued)deck(CancelChoice,generation,0,nullptr);
        pending=0;queued=false;
    }
    void clear(){down=true;cancel();}
    int read(u32 button){
        if(!host->resolve_native_name || !host->invoke_native)return -1;
        if(!tried){
            tried=true;
            const char* key="PAD::IS_CONTROL_PRESSED";
            if(host->resolve_native_name(host->ctx,{key,strlen(key)},&action)!=VISE_OK)action=0;
        }
        if(!action)return -1;
        if(host->is_menu_open){
            int32_t busy=0;
            if(host->is_menu_open(host->ctx,&busy)!=VISE_OK||busy)return -1;
        }
        vise_native_ctx_v1 v{};
        v.size=sizeof(v);v.arg_count=2;v.args[0]=0;
        v.args[1]=button;
        if(host->invoke_native(host->ctx,action,&v)!=VISE_OK||!v.return_count)return -1;
        return int(v.returns[0]&1);
    }
    void tick(bool enabled,const Catalog& latest){
        if(generation!=latest.revision){
            clear();generation=latest.revision;
        }
        if(!enabled){clear();return;}
        // VISE scripts/lib/ui_kit_game.luau: GAME_MENU_ACCEPT, GAME_MENU_BACK.
        const int state=read(0x43DBF61F);
        if(state<0){clear();return;}
        bool edge=state&&!down;
        down=state!=0;
        if(!edge&&!pending&&!queued)return;
        // Keep listening until the rendering thread consumes the selection.
        // Unavailable Back is not permission to open a page.
        if(read(0x308588E6)!=0){cancel();return;}
        const uint64_t now=GetTickCount64();
        if(queued){
            if(!edge && now<=deadline)return;
            cancel();
            if(!edge)return;
        }
        const u32 tile=u32(deck(edge?ArmChoice:Choice,generation,0,nullptr));
        if(!tile||tile>latest.count){
            if(edge&&trace)say("iFruitDeck: menu accept without stable owned selection");
            pending=0;return;
        }
        if(edge){
            pending=tile;deadline=now+120;
            if(trace)say("iFruitDeck: menu accept on owned selection");
            return;
        }
        if(tile!=pending || now>deadline+180){pending=0;return;}
        if(now<deadline)return;
        pending=0;
        queued=deck(QueueChoice,generation,tile-1,nullptr)==1;
        deadline=now+140;
        if(trace)say(queued?"iFruitDeck: queued menu selection without native event":"iFruitDeck: stale menu selection ignored");
    }
};
MenuChoice choice;

// During the short foreground browser lease, consume only the phone's menu
// controls. Do not block the gameplay layer. No persistent control changes.
// The VISE menu flag is for overlays, not the game's pause screen.
// Only sample the public game clock while the phone owns a page. A single
// duplicated tick (or timer wrap) is not evidence that gameplay is suspended.
struct GameClock {
    uint64_t readTime=0,since=0;
    u32 last=0,repeats=0;
    bool tried=false,valid=false,frozen=false;
    void clear(){valid=false;frozen=false;repeats=0;}
    bool suspended(){
        if(!tried){
            tried=true;
            const char* name="MISC::GET_GAME_TIMER";
            if(host->resolve_native_name(host->ctx,{name,strlen(name)},&readTime)!=VISE_OK)readTime=0;
            if(trace)say(readTime?"iFruitDeck: game clock available":"iFruitDeck: game clock unavailable");
        }
        if(!readTime)return false;
        vise_native_ctx_v1 v{};
        v.size=sizeof(v);
        if(host->invoke_native(host->ctx,readTime,&v)!=VISE_OK||!v.return_count){
            clear();return false;
        }
        const u32 gameMs=static_cast<u32>(v.returns[0]);
        const auto now=GetTickCount64();
        if(!valid||last!=gameMs){
            const bool resuming=frozen;
            clear();valid=true;last=gameMs;since=now;
            if(resuming&&trace)say("iFruitDeck: game clock resumed");
            // Give the game's closing event one tick, including a release
            // delivered in the first frame after the menu disappeared.
            return resuming;
        }
        if(repeats<3)++repeats;
        if(!frozen && repeats>=3 && now-since>=45){
            frozen=true;
            if(trace)say("iFruitDeck: game clock stopped; yield input");
        }
        return frozen;
    }
};
// Action identifiers use the runner's ASCII-lowercase Jenkins hash.
constexpr u32 actionId(const char* name){
    u32 h=0;
    for(;*name;name++){
        char ch=*name;
        if(ch>='A'&&ch<='Z')ch+=32;
        h+=u32(ch);h+=h<<10;h^=h>>6;
    }
    h+=h<<3;h^=h>>11;return h+(h<<15);
}
struct WebMenu {
    GameClock clock;
    // Same action order as VISE ui_kit_game: game menu, script pad, frontend.
    // Read only while we own the phone. Never disable alternate families or
    // gameplay controls. One common latch prevents a held alias firing twice.
    int family(u32 menu,u32 script,u32 front){
        const int primary=choice.read(menu);
        if(primary<0)return -1;
        const int pad=choice.read(script),uiKey=choice.read(front);
        return primary | (pad>0?2:0) | (uiKey>0?4:0);
    }
    // A mask set on the preceding script tick can also make our own
    // IS_CONTROL_PRESSED return false. Do not arm on that blind sample.
    bool maskedBack=false,draining=false;
    // Isolate the phone's Back from the first frame, even when SDL and
    // GameUI report the same physical edge on different ticks.
    int primaryBack(){return choice.read(0x308588E6);}
    uint64_t guardUntil=0,releaseOp=0;
    bool triedRelease=false,waitingRelease=false;
    // On some runners a masked action has no release event at all. Bound
    // the fallback to the original edge (not the last suppressed frame).
    // Keep a 700 ms hold isolated, but allow another Back after one second.
    static constexpr uint64_t silentReleaseLimitMs=1800;
    // Query an action edge, not the level: the previous mask can turn
    // IS_CONTROL_PRESSED into a zero even when the player is still holding.
    // Never read raw keys or force-enable an action disabled by another UI.
    bool released(){
        if(!waitingRelease)return false;
        if(!triedRelease){
            triedRelease=true;
            const char* name="PAD::IS_CONTROL_JUST_RELEASED";
            if(host->resolve_native_name(host->ctx,{name,strlen(name)},&releaseOp)!=VISE_OK)
                releaseOp=0;
            if(trace)say(releaseOp?"iFruitDeck: back release available":"iFruitDeck: back release unavailable");
        }
        if(!releaseOp)return false;
        vise_native_ctx_v1 v{};
        v.size=sizeof(v);v.arg_count=2;v.args[1]=0x308588E6;
        if(host->invoke_native(host->ctx,releaseOp,&v)!=VISE_OK||!v.return_count)return false;
        return (v.returns[0]&1)!=0;
    }
    int lastBack=-2;
    void report(int mask,bool armed,int accept,int offer){
        if(!trace||mask==lastBack)return;
        lastBack=mask;
        char line[120];
        std::snprintf(line,sizeof(line),"iFruitDeck: back inputs=%d edge=%d accept=%d offer=%d",mask,int(armed),accept,offer);
        say(line);
    }
    void yieldToGame(){
        deck(WebRoute,0,2,nullptr);
        if(active)deck(WebBack,0,0,nullptr);
        active=false;backDown=true;maskedBack=false;guardUntil=0;draining=false;waitingRelease=false;
    }
    uint64_t op=0;
    bool tried=false,active=false,backDown=true;
    bool isolate(u32 button){
        vise_native_ctx_v1 v{};
        v.size=sizeof(v);v.arg_count=3;v.args[1]=button;v.args[2]=1;
        return host->invoke_native(host->ctx,op,&v)==VISE_OK;
    }
    void isolateExit(){
        // The title can still be on the phone desktop ("Exit"). Never
        // disable Pause, unrelated gameplay inputs or the whole controller.
        isolate(0x308588E6);
        isolate(0x22A3B800);
        isolate(0x156F7119);
        isolate(actionId("INPUT_CELLPHONE_CANCEL"));
    }
    void isolateCamera(){
        constexpr u32 look[]={actionId("INPUT_LOOK_LR"),actionId("INPUT_LOOK_UD"),
            actionId("INPUT_LOOK_UP_ONLY"),actionId("INPUT_LOOK_DOWN_ONLY"),
            actionId("INPUT_LOOK_LEFT_ONLY"),actionId("INPUT_LOOK_RIGHT_ONLY"),
            actionId("INPUT_VEH_LOOK_LR"),actionId("INPUT_VEH_LOOK_UD")};
        for(u32 a:look)isolate(a);
    }
    void reset(){
        clock.clear();
        deck(WebRoute,0,0,nullptr);
        if(active)deck(WebBack,0,0,nullptr);
        active=false;backDown=true;maskedBack=false;guardUntil=0;draining=false;waitingRelease=false;
    }
    void tick(bool owned,bool visible=false){
        // A consumed Back edge can outlive the browser frame. Never take
        // control on an unrelated grid, while unfocused or in a game menu.
        const auto sampledAt=GetTickCount64();
        const int physicalBack=visible?deck(BackLatch,0,0,nullptr):0;
        // SDL/ReShade can retire WEB before this script even samples Back.
        // A physical release overrides any longer semantic safety timer.
        if(physicalBack){guardUntil=0;waitingRelease=false;backDown=true;}
        const bool onGrid=!owned && visible && (physicalBack ||
            (active && op && guardUntil && deck(GridActive,0,0,nullptr)==1));
        const bool tail=onGrid && (physicalBack || sampledAt<guardUntil);
        if(onGrid && !tail && waitingRelease && trace)
            say("iFruitDeck: grid guard elapsed without release");
        if((!owned && !tail) || !host->resolve_native_name || !host->invoke_native){
            reset();return;
        }
        if(host->is_menu_open){
            int32_t busy=0;
            if(host->is_menu_open(host->ctx,&busy)!=VISE_OK){reset();return;}
            if(busy){clock.clear();yieldToGame();return;}
        }
        if(clock.suspended()){yieldToGame();return;}
        if(!tried){
            tried=true;
            const char* key="PAD::DISABLE_CONTROL_ACTION";
            if(host->resolve_native_name(host->ctx,{key,strlen(key)},&op)!=VISE_OK)op=0;
        }
        if(!op){reset();return;}
        if(waitingRelease && (tail||owned)){
            const bool expired=sampledAt>=guardUntil;
            if(expired||released()){
                if(trace)say(expired?"iFruitDeck: back guard expired":"iFruitDeck: back released");
                guardUntil=0;waitingRelease=false;
                if(tail){reset();return;}
            }
        }
        if(tail){
            deck(WebRoute,0,0,nullptr);
            isolateExit();
            if(!draining&&trace)say("iFruitDeck: guarding grid back");
            draining=true;
            return;
        }
        if(draining)reset();
        // Sample the game's binding before masking it for the grid. A release
        // inside the current foreground lease must precede the first edge.
        const int primary=primaryBack();
        const int back=primary<0?-1:primary|(choice.read(0x22A3B800)>0?2:0)|(choice.read(0x156F7119)>0?4:0);
        const bool pressed=!physicalBack && back>0 && !backDown;
        const int accept=pressed?family(0x43DBF61F,0x37933367,0xC7B5340A):0;
        // Consume a new press before returning to GameUI, not every idle
        // frame. Keep the latch across the first masked zero, so holding
        // Cancel cannot dismiss two consecutive panels.
        if(back!=0 || !maskedBack)backDown=back!=0;
        const auto now=GetTickCount64();
        maskedBack=physicalBack || back!=0 || now<guardUntil;
        if(physicalBack)backDown=true;
        // GAME_MENU_* only, in SDK UI-kit order (up/down/left/right,
        // accept/back/alt/extra). Steering and the gameplay actions stay live.
        constexpr u32 buttons[]={0x911CB09E,0x4403F97F,0xAD7FCC5B,0x65F9EC5B,
            0x43DBF61F,0x308588E6,0xFBD7B3E6,0xD596CFB0};
        for(const auto button:buttons){
            // An unreadable action is not a release. Leave it isolated.
            vise_native_ctx_v1 v{};
            v.size=sizeof(v);v.arg_count=3;v.args[1]=button;v.args[2]=1;
            if(host->invoke_native(host->ctx,op,&v)!=VISE_OK){
                op=0;reset();return;
            }
        }
        if(maskedBack)isolateExit();
        else isolate(actionId("INPUT_CELLPHONE_CANCEL"));
        if(deck(BrowserPadActive,0,0,nullptr)==1)isolateCamera();
        // Leave movement, steering, throttle, brakes and pause to the title.
        deck(WebRoute,0,1,nullptr);
        // Dispatch only when the grid was isolated successfully. The render
        // callback still owns keyboard editing and a locally observed press.
        int offer=-1;
        if(back<0 || accept!=0)deck(WebBack,0,0,nullptr);
        else if(pressed)offer=deck(WebBack,0,1,nullptr);
        // An edit, an Esc press or a conflicting accept is not a grid exit.
        if(!physicalBack && (offer>0 || (pressed && accept==0 && (back&1)))){
            // Only a primary action can leak into the native game grid.
            // A missing release event must never leave the user trapped.
            waitingRelease=(back&1)!=0;
            guardUntil=now+(waitingRelease?silentReleaseLimitMs:240);
        }
        report(back,pressed,accept,offer);
        if(!active&&trace)say("iFruitDeck: isolated web navigation");
        active=true;
    }
};
WebMenu webMenu;

// A gap in visibility invalidates both unconsumed launch paths. It is not
// evidence that an existing page closed. Do not read or consume controls.
void gap(){
    choice.clear();
    webMenu.tick(false);
    deck(InvalidateSelection,0,0,nullptr);
    if(++stalled>=90){
        phase(Stage::Unavailable,"iFruitDeck: phone service stalled; withdrawing home entries");
        retire(true);
    }
}

u32 retryAt=0,ticks=0,ackRevision=0,ackCount=0,matched=0;
// A removed registration leaves a reusable VISE slot even after our compact
// list shifts left. Refill from that slot before publishing a new order.
u32 dirtyFrom=6;
// Cold start must not depend on every optional favicon decoding. Register
// the browser first as in Q5.8.4. Keep each slot and its real id together.
void FirstFill(const Catalog& c,bool visible){
    while(current.count<c.count){
        const u32 i=current.count;
        if(!deck(State,c.revision,0,nullptr))break;
        auto image=picture(c,i);
        if(image){
            if(!add(c,i,image,i,visible))break;
            continue;
        }
        if(!i){say("iFruitDeck: browser picture not ready; retrying");break;}
        if(shared::active)break; // retry the exact slot, never label real pixels as a placeholder
        // One unavailable dynamic image cannot take the whole grid down.
        // Publish the actual placeholder token for focus recognition, and
        // retry only this picture between fills, never while it has focus.
        Catalog tmp=c;
        memset(tmp.tiles[i].icon,0,sizeof(tmp.tiles[i].icon));
        memcpy(tmp.tiles[i].icon,"letter",7);
        image=picture(tmp,i);
        if(!image||!add(tmp,i,image,i,visible))break;
        say("iFruitDeck: registered shortcut with temporary picture");
    }
}
void sync_grid(const Catalog& c,bool visible){
    if(ticks<retryAt)return;
    retryAt=ticks+12;
    if(!deck(State,c.revision,0,nullptr))return;
    if(visible)choice.clear();
    collect();
    deferred=false;
    if(!current.count){
        dirtyFrom=6;
        FirstFill(c,visible);
    }else if(visible){
        // While visible remove only deleted IDs. Do not let a new registration
        // jump into a hole ahead of still-visible neighbours.
        for(u32 j=current.count;j>1;){
            --j;
            if(locate(c,current.tiles[j].id)!=c.count)continue;
            if(!done(ui.phone_app_remove(ui.ctx,entries[j].id)))return;
            if(j+1<current.count&&j<dirtyFrom)dirtyFrom=j;
            forget(j);
        }
        bool prefix=current.count<=c.count;
        for(u32 i=0;i<current.count;i++){
            if(i>=c.count||strcmp(current.tiles[i].id,c.tiles[i].id))prefix=false;
            if(i>=c.count||memcmp(&current.tiles[i],&c.tiles[i],sizeof(Tile)))deferred=true;
        }
        if(prefix&&dirtyFrom==6){
            FirstFill(c,true);
        }
        if(current.count!=c.count||dirtyFrom!=6)deferred=true;
    }else{
        // Only between fills: re-register the changed suffix in logical order.
        // Never "fix" the order by swapping the local holders alone.
        u32 first=0;
        // Removing and adding an app is an append in GameUI, even if its
        // logical ID is unchanged. Refill from the first changed tile, not
        // just the first changed ID. Only do this while the phone is closed.
        while(first<current.count&&first<c.count&&first<dirtyFrom&&
              !memcmp(&current.tiles[first],&c.tiles[first],sizeof(Tile)))++first;
        for(u32 i=first;i<c.count&&i<current.count;i++)
            if(!picture(c,i))return;
        if(!deck(State,c.revision,0,nullptr))return;
        while(current.count>first){
            const u32 j=current.count-1;
            if(!done(ui.phone_app_remove(ui.ctx,entries[j].id)))return;
            forget(j);
        }
        dirtyFrom=6;
        FirstFill(c,false);
    }
    if(!current.count)return;
    current.bytes=sizeof(Catalog);
    current.revision=c.revision;
    matched=0;
    if(!deck(SetGrid,c.revision,current.count,&current)){current.revision=0;return;}
    ackRevision=c.revision;ackCount=matched=current.count;
    bool artPending=false;
    for(u32 i=0;i<current.count&&i<c.count;i++)
        if(strcmp(current.tiles[i].icon,c.tiles[i].icon)!=0)artPending=true;
    if((current.count!=c.count||artPending)&&!deferred){
        current.revision=0;
        if(artPending)retryAt=ticks+120;
    }
    else{
        retryAt=0;
        phase(Stage::Active,"iFruitDeck: native grid synchronized");
    }
    if(visible)deck(GridPending,c.revision,(queued||deferred||current.count!=c.count)?1:0,nullptr);
    collect();
}

// Use the SDK input owner, not a hardcoded trainer key. The game alone
// decides whether to open the phone. Also drain any Accept on menu close.
uint64_t yieldUntil=0;
bool hostBusy(){
    int32_t open=0;
    const auto now=GetTickCount64();
    const bool known=host->is_menu_open&&host->is_menu_open(host->ctx,&open)==VISE_OK;
    const bool renderBusy=deck(RenderMenu,0,0,nullptr)==1;
    if(!known||open||renderBusy)yieldUntil=now+150;
    const bool busy=now<yieldUntil;
    deck(HostMenu,0,busy?1:0,nullptr);
    u32 status=busy?2u:0u;
    if(busy){
        choice.clear();webMenu.yieldToGame();
        // Yield every browser path. While the trainer owns navigation,
        // isolate the corresponding GAME actions, not the physical inputs.
        // Leave movement, steering, camera axes and pause untouched.
        if((known||renderBusy)&&host->resolve_native_name&&host->invoke_native){
            static uint64_t mask=0;
            const char* name="PAD::DISABLE_CONTROL_ACTION";
            if(!mask)host->resolve_native_name(host->ctx,{name,strlen(name)},&mask);
            // WorldSmith consumes arrows itself. ReShade may still deliver
            // the same keys to the runner's D-pad. Ignore only UI actions,
            // including the initial phone-up action when the phone is hidden.
            constexpr u32 phoneActions[]={actionId("INPUT_PHONE"),actionId("INPUT_OPEN_PHONE"),
                actionId("INPUT_CELLPHONE_UP"),actionId("INPUT_CELLPHONE_DOWN"),
                actionId("INPUT_CELLPHONE_LEFT"),actionId("INPUT_CELLPHONE_RIGHT"),
                actionId("INPUT_CELLPHONE_SELECT"),actionId("INPUT_CELLPHONE_CANCEL"),
                actionId("INPUT_SCRIPT_PAD_UP"),actionId("INPUT_SCRIPT_PAD_DOWN"),
                actionId("INPUT_SCRIPT_PAD_LEFT"),actionId("INPUT_SCRIPT_PAD_RIGHT"),
                0x911CB09E,0x4403F97F,0xAD7FCC5B,0x65F9EC5B,0x43DBF61F,0x308588E6,
                actionId("INPUT_FRONTEND_UP"),actionId("INPUT_FRONTEND_DOWN"),
                actionId("INPUT_FRONTEND_LEFT"),actionId("INPUT_FRONTEND_RIGHT"),
                actionId("INPUT_FRONTEND_ACCEPT"),actionId("INPUT_FRONTEND_CANCEL")};
            if(mask)status=1;
            if(mask)for(u32 group:{0u,2u})for(auto action:phoneActions){
                vise_native_ctx_v1 v{};v.size=sizeof(v);v.arg_count=3;
                v.args[0]=group;v.args[1]=action;v.args[2]=1;
                if(host->invoke_native(host->ctx,mask,&v)!=VISE_OK)status=3;
            }
        }
    }
    // "submitted" reports only API success, not the game's reaction.
    deck(MaskStatus,0,status,nullptr);
    return busy;
}
int lastShown=-1;
void noteVisible(int32_t shown){
    if(!trace || lastShown==int(shown!=0))return;
    lastShown=int(shown!=0);
    say(shown?"iFruitDeck: GameUI visible":"iFruitDeck: GameUI hidden");
}
void VISE_CALL step(void*,double){
    ++ticks;
    if(waitTicks>0){--waitTicks;return;}
    if(retiring){if(!release_all())waitTicks=15;return;}
    if(disabled)return;
    // The SDK host can start the plugin without a game. Bind only on the
    // script thread; never load another module or claim a tile before readiness.
    if(!query){
        auto core=GetModuleHandleW(L"vise_core.dll");
        if(!core){
            phase(Stage::WaitingForCore,"iFruitDeck: no GameUI core yet; fallback unchanged");
            waitTicks=30;return;
        }
        query=reinterpret_cast<Query>(GetProcAddress(core,"vise_core_get_gameui_api"));
        if(!query){
            phase(Stage::Unavailable,"iFruitDeck: missing GameUI export; fallback unchanged");
            disabled=true;return;
        }
    }
    if(!deck){
        auto mod=GetModuleHandleW(L"iFruitDeck.dll");
        if(!mod){phase(Stage::WaitingForDeck,"iFruitDeck: waiting for browser module");waitTicks=30;return;}
        deck=reinterpret_cast<DeckFn>(GetProcAddress(mod,"DeckNativeV2"));
        if(!deck){disabled=true;say("iFruitDeck: incompatible deck, keeping fallback");return;}
    }
    const bool busy=hostBusy();
    Catalog c{}; c.bytes=sizeof(c);
    if(!deck(Read,0,0,&c)){
        if(leased){
            int32_t visible=0;
            const auto state=ui.phone_is_open(ui.ctx,&visible);
            if(state==VISE_ERR_UNAVAILABLE){gap();return;}
            if(state!=VISE_OK){retire(true);return;}
            noteVisible(visible);
            if(!visible)deck(Hide,0,0,nullptr);
            if(!busy)webMenu.tick(visible && deck(WebActive,0,0,nullptr)==1,visible!=0);
        }
        choice.clear();
        if(!leased)phase(Stage::WaitingForCatalog,"iFruitDeck: waiting for browser catalogue");
        return;
    }
    if(!c.revision||!c.count||c.count>6){retire(true);return;}
    if(!leased){
        vise_gameui_api_v1 api{};
        if(!query(&api,sizeof(api))||!valid(api)){
            deck(HomeStatus,0,9,nullptr);
            phase(Stage::WaitingForTable,"iFruitDeck: GameUI/event table not ready; fallback unchanged");
            waitTicks=30;return;
        }
        ui=api;
        int32_t open=0;
        // Acquire also checks the actual mode: an active fallback selection
        // cannot be replaced. An already visible idle phone need not close.
        if(ui.phone_is_open(ui.ctx,&open)!=VISE_OK){
            deck(HomeStatus,0,10,nullptr);
            phase(Stage::WaitingForHome,"iFruitDeck: waiting for phone service");
            return;
        }
        if(!deck(Acquire,c.revision,0,nullptr)){deck(HomeStatus,0,11,nullptr);return;}
        choice.clear();
        leased=true;queued=deferred=false;dirtyFrom=6;
        retryAt=ackRevision=ackCount=matched=0;sync_grid(c,open!=0);
        if(!current.count){
            deck(HomeStatus,0,12,nullptr);
            say("iFruitDeck: initial grid not ready; next attempt in 12 ticks");
            retire(false);waitTicks=12;return;
        }
    }
    int32_t shown=0;
    const auto state=ui.phone_is_open(ui.ctx,&shown);
    if(state==VISE_ERR_UNAVAILABLE){gap();return;}
    if(state!=VISE_OK){retire(true);return;}
    noteVisible(shown);
    if(!busy)webMenu.tick(shown && deck(WebActive,0,0,nullptr)==1,shown!=0);
    if(!shown){
        deck(Hide,0,0,nullptr);
    }
    if(!shown&&(deferred||queued||dirtyFrom<6)){queued=false;current.revision=0;retryAt=0;deck(GridPending,c.revision,0,nullptr);}
    if(c.revision!=current.revision&&(!shown||deck(WebActive,0,0,nullptr)==1||deck(GridActive,0,0,nullptr)==1)){
        sync_grid(c,shown!=0);
    }
    if((ticks%120)==0)collect();
    bool sent=false,interrupted=false;
    for(u32 i=0;i<current.count;i++){
        auto &e=entries[i];u32 opened=0;
        auto rc=ui.phone_app_poll(ui.ctx,e.id,&opened);
        if((rc==VISE_ERR_UNAVAILABLE||rc==VISE_ERR_NOT_FOUND)&&!opened){interrupted=true;continue;}
        if(rc!=VISE_OK){say("iFruitDeck: event stream unavailable");retire(true);return;}
        if(!busy && !sent && shown && opened==e.id && deck(State,c.revision,0,nullptr)==1){
            // A failed picture decode must not strand the previous grid.
            // The bridge resolves each still-registered slot by stable id.
            const u32 logical=locate(c,current.tiles[i].id);
            sent=logical<c.count&&deck(Launch,c.revision,logical,nullptr)==1;
            if(trace)say(sent?"iFruitDeck: home event accepted":"iFruitDeck: home event ignored");
        }
    }
    // A transient missed tick is not a permanent failure. If the event
    // service stays unavailable, do not strand an unresponsive native grid.
    choice.tick(!busy && !sent && shown && matched==current.count && matched==ackCount &&
                deck(State,c.revision,0,nullptr)==1,c);
    // Closed phones still drain stale events. The event queue is allowed
    // to be unavailable until a grid is actually shown.
    if(!shown || !interrupted)stalled=0;
    // A queued new id may report UNAVAILABLE until the next phone
    // fill. Keep the stable-selection path and other event streams live.
}
}
// Called once outside the loader lock by the catalogue worker, never from
// DllMain. ViceHook owns the cooperative script lifetime and cancellation.
extern "C" __declspec(dllexport) int WINAPI DeckJoinShared(HMODULE local){
    if(!local||host)return -1;
    auto vh=GetModuleHandleW(L"ViceHook.dll");
    auto core=GetModuleHandleW(L"vise_core.dll");
    auto mod=GetModuleHandleW(L"iFruitDeck.dll");
    if(!core||!vh||!mod)return 0;
    shared::Register reg=nullptr;
    if(!shared::get(core,"vise_core_get_gameui_api",query)||
       !shared::get(vh,"scriptRegister",reg)||!shared::get(vh,"scriptWait",shared::wait)||
       !shared::get(vh,"nativeInit",shared::begin)||!shared::get(vh,"nativePush64",shared::push)||
       !shared::get(vh,"nativeCall",shared::call)||!shared::get(vh,"nativeExists",shared::exists)||
       !shared::get(mod,"DeckPixels",shared::pixels)||!shared::get(mod,"DeckNativeV2",deck))return -1;
    // Query a size-tagged table only; actual GameUI calls require a script.
    vise_gameui_api_v1 info{};
    if(!query(&info,sizeof(info))||!shared::exists(shared::actions[0].id))return 0;
    if(info.version!=VISE_GAMEUI_API_VERSION||
       info.size<offsetof(vise_gameui_api_v1,picture_rgba)+sizeof(info.picture_rgba)||
       !info.picture_rgba)return -1;
    shared::services.log=shared::log;
    shared::services.invoke_native=shared::invoke;
    shared::services.resolve_native_name=shared::resolve;
    shared::services.is_menu_open=shared::menu;
    host=&shared::services;
    shared::active=true;
    reg(local,[](){
        for(;;){
            step(nullptr,0);
            if(disabled&&!retiring)break;
            shared::wait(0);
        }
        deck(HostMenu,0,0,nullptr);
    });
    return 1;
}
VISE_PLUGIN_ENTRY(const vise_host_api_v1* h,vise_plugin_info_v1* info){
    if(!vise_host_compatible(h))return VISE_ERR_ABI_MISMATCH;
    if(!info||!h->log||!h->register_tick||!h->unregister_tick||!h->query_capability)return VISE_ERR_INVALID_ARG;
    if(host)return VISE_ERR_ALREADY_REGISTERED;
    int32_t supported=0;
    if(h->query_capability(h->ctx,{"script_tick",11},&supported)!=VISE_OK||!supported)return VISE_ERR_NOT_SUPPORTED;
    webMenu={};choice={};yieldUntil=0;
    host=h;disabled=false;retiring=false;waitTicks=0;
    stage=Stage::Initial;stalled=0;
    trace=GetEnvironmentVariableW(L"PD_TRACE",nullptr,0)>0;
    auto rc=h->register_tick(h->ctx,step,nullptr,&tick);
    if(rc!=VISE_OK){host=nullptr;return rc;}
    lastShown=-1;
    *info={sizeof(*info),VISE_ABI_MAJOR,VISE_ABI_MINOR,{"iFruitDeck Home",15},{"0.5.8.10",8},{"iFruitDeck",10}};
    return VISE_OK;
}
VISE_PLUGIN_SHUTDOWN(const vise_host_api_v1* h){
    if(!host||h!=host)return;
    h->unregister_tick(h->ctx,tick);
    // Shutdown is on the worker, not a script tick. Never call GameUI here.
    // Use cold uninstall with the game shut down, not live plugin reload.
    if(leased)deck(Release,0,0,nullptr);
    if(deck)deck(HostMenu,0,0,nullptr);
    say("iFruitDeck: script tick removed");
    host=nullptr;tick={};query=nullptr;deck=nullptr;ui={};current={};
    for(auto &e:entries)e={};
    for(auto &image:images)image={};
    leased=false;disabled=true;
}
