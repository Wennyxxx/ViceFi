// iFruitDeck: supported ReShade API 20, D3D12 only. Not a post-process overlay.
// Links to our own RC6.2 ABI. No game memory, addresses or private runner API.
#define ImTextureID ImU64
#define IMGUI_DISABLE_OBSOLETE_FUNCTIONS
#include "upstream/deps/imgui/imgui.h"
#include <reshade.hpp>
#include <d3d12.h>
#include <atomic>
#include <mutex>
#include <cstdint>
#include <cstdio>
#include <array>
#include <filesystem>
#include <fstream>
#include <string_view>
#include <charconv>

#include <SDL3/SDL_init.h>
#include <SDL3/SDL_gamepad.h>
#include <SDL3/SDL_version.h>
namespace api=reshade::api;
using event=reshade::addon_event;
using usage=api::resource_usage;
using u32=uint32_t;
using u64=uint64_t;
struct Deck {
    u32 version;
    u32 (WINAPI *mode)();
    void (WINAPI *observe)(uintptr_t,u64,const uint8_t*,size_t);
    u32 (WINAPI *paint)(uintptr_t,u64,uint8_t*,size_t);
    u32 (WINAPI *message)(uintptr_t,u32,uintptr_t,intptr_t);
    u32 (WINAPI *poll)(u32,u32,float,float,float,float);
};
extern "C" __declspec(dllimport) const Deck* WINAPI iFruitDeckV2();
namespace {
constexpr u32 W=512,H=1024,First=308,Rows=624,Crop=W*Rows*4,Full=W*H*4;
constexpr api::subresource_box crop={0,First,0,W,First+Rows,1};
struct Slot {
    api::resource read{},write{};
    api::command_list* owner{};
    ID3D12CommandQueue* queue{};
    api::fence completion{};
    DWORD submitter{};
    u64 key{},frame{},ticket{};
    u64 sampledAt=0;
    bool retired=false,sample=true;
};
static std::array<Slot,12> ring{};
static std::atomic_uint64_t epoch{1};
static std::atomic_uint pending{0};
static std::mutex guard;
static u64 serial=0,painted=0,observed=0,skips=0;
static api::device* dev=nullptr;
static u64 firstGridAt=0,firstGridKey=0;
static const Deck* deck=nullptr;
static bool verbose=false;
static bool background=false;
static u64 repeats=0,repairs=0,misses=0;
static HWND game=nullptr;
static std::array<bool,256> held{};
static std::array<bool,256> preFocus{};
static bool prime=false;
// Full uses native GameUI navigation only. No simulated pad or injected taps.
// No new controllers: borrow a single, already-open SDL3 controller from
// the host. Nothing is opened, closed, pumped, grabbed or mapped by this reader.
// Read only inside the foreground browser. No text or OS keyboard data.
struct BrowserPad {
    struct Sample {
        SDL_JoystickID id=0;
        u32 bits=0;
        float x=0,y=0;
    };
    HMODULE library=nullptr;
    decltype(&SDL_GetVersion) version=nullptr;
    decltype(&SDL_WasInit) ready=nullptr;
    decltype(&SDL_LockJoysticks) lock=nullptr;
    decltype(&SDL_UnlockJoysticks) unlock=nullptr;
    decltype(&SDL_GetGamepads) list=nullptr;
    decltype(&SDL_free) release=nullptr;
    decltype(&SDL_GetGamepadFromID) fromId=nullptr;
    decltype(&SDL_GamepadConnected) connected=nullptr;
    decltype(&SDL_GetGamepadButton) button=nullptr;
    decltype(&SDL_GetGamepadAxis) axis=nullptr;
    bool available=false;
    SDL_JoystickID selected=0;
    bool armed=false,backHeld=false;
    ULONGLONG scanAt=0;
    void clear(){selected=0;armed=false;backHeld=false;scanAt=0;}
    bool bind(){
        HMODULE loaded=GetModuleHandleW(L"SDL3.dll");
        if(!loaded){library=nullptr;available=false;return false;}
        if(loaded==library)return available;
        library=loaded;available=false;
#define IFD_BIND(f,n) if(!(f=reinterpret_cast<decltype(f)>(GetProcAddress(library,#n))))return false
        IFD_BIND(version,SDL_GetVersion);
        IFD_BIND(ready,SDL_WasInit);
        IFD_BIND(lock,SDL_LockJoysticks);
        IFD_BIND(unlock,SDL_UnlockJoysticks);
        IFD_BIND(list,SDL_GetGamepads);
        IFD_BIND(release,SDL_free);
        IFD_BIND(fromId,SDL_GetGamepadFromID);
        IFD_BIND(connected,SDL_GamepadConnected);
        IFD_BIND(button,SDL_GetGamepadButton);
        IFD_BIND(axis,SDL_GetGamepadAxis);
#undef IFD_BIND
        available=version()>=3002000 && version()<4000000;
        return available;
    }
    Sample read(SDL_JoystickID ignored){
        if(!bind() || !ready(SDL_INIT_GAMEPAD)){clear();return {};}
        const auto now=GetTickCount64();
        if(!selected && now<scanAt)return {};
        lock();
        struct Unlock { decltype(&SDL_UnlockJoysticks) fn; ~Unlock(){fn();} } done{unlock};
        if(now>=scanAt){
            int count=0;auto ids=list(&count);
            SDL_JoystickID id=0;
            if(ids){
                for(int i=0;i<count;i++){
                    if(ids[i]==ignored || !fromId(ids[i]))continue;
                    if(id){id=0;break;} // don't guess which user owns two controllers
                    id=ids[i];
                }
                release(ids);
            }
            if(id!=selected){selected=id;armed=false;}
            scanAt=now+350;
        }
        if(!selected)return {};
        auto pad=fromId(selected);
        if(!pad || selected==ignored || !connected(pad)){clear();return {};}
        Sample result{selected};
        constexpr SDL_GamepadButton names[]={SDL_GAMEPAD_BUTTON_SOUTH, SDL_GAMEPAD_BUTTON_EAST,
            SDL_GAMEPAD_BUTTON_WEST,SDL_GAMEPAD_BUTTON_NORTH,SDL_GAMEPAD_BUTTON_DPAD_UP,
            SDL_GAMEPAD_BUTTON_DPAD_DOWN,SDL_GAMEPAD_BUTTON_DPAD_LEFT,SDL_GAMEPAD_BUTTON_DPAD_RIGHT,
            SDL_GAMEPAD_BUTTON_LEFT_SHOULDER,SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER,SDL_GAMEPAD_BUTTON_RIGHT_STICK};
        for(u32 i=0;i<11;++i)if(button(pad,names[i]))result.bits|=4u<<i;
        // Reserve the left stick and triggers for steering and throttle.
        result.x=float(axis(pad,SDL_GAMEPAD_AXIS_RIGHTX))/32768.f;
        result.y=-float(axis(pad,SDL_GAMEPAD_AXIS_RIGHTY))/32768.f;
        if(!armed){
            armed=result.bits==0 && result.x>=-0.2f && result.x<=0.2f && result.y>=-0.2f && result.y<=0.2f;
            return {selected};
        }
        return result;
    }
};

static BrowserPad webPad;
// Poll only the foreground game's ReShade input. A pending printable tap
// lives for at most one frame, never outside the active text field.
struct PhoneKeys {
    u32 vk=0;
    bool shift=false;
    HKL layout=nullptr;
    ULONGLONG pendingAt=0,repeatAt=0;
};
static PhoneKeys textKeys;
// Resolve the same local bindings.ini candidates as VODKA. Read only the
// phone's six actions; no writes, no hooks, no polling of OS input state.
struct PhoneBindings {
    using Map=std::array<u32,256>;
    static constexpr u32 select=4,back=8,up=64,down=128,left=256,right=512;
    static constexpr int wheelUp=14,wheelDown=15;
    static Map defaults(){
        Map m{};
        m[VK_SHIFT]=m[VK_LSHIFT]=m[VK_RSHIFT]=m[VK_RETURN]=select;
        m['R']=m[VK_BACK]=back;
        m[VK_UP]=up;m[VK_DOWN]=down;m[VK_LEFT]=left;m[VK_RIGHT]=m['E']=right;
        return m;
    }
    Map keys=defaults();
    ULONGLONG nextRead=0,stamp=0;
    DWORD length=0;
    std::wstring path;
    static std::wstring env(const wchar_t* name){
        wchar_t value[4096]={};
        auto n=GetEnvironmentVariableW(name,value,4096);
        return n && n<4096 ? std::wstring(value,n) : std::wstring{};
    }
    static bool local(const std::filesystem::path& p){
        if(!p.is_absolute()||p.native().size()<3||p.native()[1]!=L':')return false;
        return GetDriveTypeW(p.root_path().c_str())==DRIVE_FIXED;
    }
    static std::wstring locate(){
        namespace fs=std::filesystem;
        fs::path file=env(L"LARP_MNK_BINDINGS");
        if(!file.empty()){
            if(!file.has_root_name()&&!file.has_root_directory())file=fs::absolute(file);
            return local(file)?file.native():L"";
        }
        wchar_t exe[4096]={};
        auto n=GetModuleFileNameW(nullptr,exe,4096);
        if(n&&n<4096){
            auto dir=fs::path(exe).parent_path();
            if(local(dir)){
                if(!_wcsicmp(dir.filename().c_str(),L"bin")){
                    auto parent=dir.parent_path()/L"bindings.ini";
                    if(fs::is_regular_file(parent))return parent.native();
                }
                if(fs::is_regular_file(dir/L"bindings.ini"))return (dir/L"bindings.ini").native();
            }
        }
        fs::path root=env(L"LARP_DATA_DIR");
        if(root.empty())root=env(L"LOCALAPPDATA");
        return local(root)?(root/L"larp"/L"bindings.ini").native():L"";
    }
    using S=std::string_view;
    static S trim(S v){
        auto first=v.find_first_not_of(" \t\r");
        return first==S::npos?S{}:v.substr(first,v.find_last_not_of(" \t\r")-first+1);
    }
    static unsigned vk(S name){
        if(name.size()==1&&((name[0]>='A'&&name[0]<='Z')||(name[0]>='0'&&name[0]<='9')))return name[0];
        if(name.starts_with("0X")){
            unsigned k=0;
            auto stop=name.data()+name.size();
            auto r=std::from_chars(name.data()+2,stop,k,16);
            return r.ec==std::errc{}&&r.ptr==stop&&k<255?k:0;
        }
        static constexpr std::pair<S,unsigned> table[]={
            {"MOUSE1",1},{"LMB",1},{"LEFTMOUSE",1},
            {"MOUSE2",2},{"RMB",2},{"RIGHTMOUSE",2},
            {"MOUSE3",4},{"MMB",4},
            {"MOUSE4",5},{"XBUTTON1",5},
            {"MOUSE5",6},{"XBUTTON2",6},
            {"WHEELUP",wheelUp},
            {"WHEELDOWN",wheelDown},
            {"BACKSPACE",8},{"BACK",8},
            {"TAB",9},
            {"ENTER",13},{"RETURN",13},
            {"SHIFT",16},
            {"LSHIFT",0xA0},{"LEFT_SHIFT",0xA0},{"LEFTSHIFT",0xA0},
            {"RSHIFT",0xA1},{"RIGHT_SHIFT",0xA1},{"RIGHTSHIFT",0xA1},
            {"CTRL",17},{"CONTROL",17},
            {"LCTRL",0xA2},{"LCONTROL",0xA2},{"LEFT_CTRL",0xA2},{"LEFTCTRL",0xA2},
            {"RCTRL",0xA3},{"RCONTROL",0xA3},{"RIGHT_CTRL",0xA3},{"RIGHTCTRL",0xA3},
            {"ALT",18},{"MENU",18},
            {"LALT",0xA4},{"LMENU",0xA4},{"LEFT_ALT",0xA4},{"LEFTALT",0xA4},
            {"RALT",0xA5},{"RMENU",0xA5},{"RIGHT_ALT",0xA5},{"RIGHTALT",0xA5},
            {"CAPSLOCK",0x14},{"CAPS",0x14},
            {"ESC",27},{"ESCAPE",27},
            {"SPACE",32},{"SPACEBAR",32},
            {"PAGEUP",0x21},{"PGUP",0x21},
            {"PAGEDOWN",0x22},{"PGDN",0x22},
            {"END",0x23},
            {"HOME",0x24},
            {"LEFT",37},{"ARROW_LEFT",37},
            {"UP",38},{"ARROW_UP",38},
            {"RIGHT",39},{"ARROW_RIGHT",39},
            {"DOWN",40},{"ARROW_DOWN",40},
            {"INSERT",0x2D},{"INS",0x2D},
            {"DELETE",0x2E},{"DEL",0x2E},
            {"NUM0",0x60},{"NUMPAD0",0x60},
            {"NUM1",0x61},{"NUMPAD1",0x61},
            {"NUM2",0x62},{"NUMPAD2",0x62},
            {"NUM3",0x63},{"NUMPAD3",0x63},
            {"NUM4",0x64},{"NUMPAD4",0x64},
            {"NUM5",0x65},{"NUMPAD5",0x65},
            {"NUM6",0x66},{"NUMPAD6",0x66},
            {"NUM7",0x67},{"NUMPAD7",0x67},
            {"NUM8",0x68},{"NUMPAD8",0x68},
            {"NUM9",0x69},{"NUMPAD9",0x69},
            {"F1",0x70},
            {"F2",0x71},
            {"F3",0x72},
            {"F4",0x73},
            {"F5",0x74},
            {"F6",0x75},
            {"F7",0x76},
            {"F8",0x77},
            {"F9",0x78},
            {"F10",0x79},
            {"F11",0x7A},
            {"F12",0x7B},
            {"SEMICOLON",0xBA},
            {"EQUALS",0xBB},{"PLUS",0xBB},
            {"COMMA",0xBC},
            {"MINUS",0xBD},
            {"PERIOD",0xBE},{"DOT",0xBE},
            {"SLASH",0xBF},
            {"GRAVE",0xC0},{"TILDE",0xC0},
            {"LBRACKET",0xDB},
            {"BACKSLASH",0xDC},
            {"RBRACKET",0xDD},
            {"QUOTE",0xDE},{"APOSTROPHE",0xDE},
        };
        for(auto pair:table)if(name==pair.first)return pair.second;
        return 0;
    }
    static bool parse(std::string& raw,Map& result){
        for(auto& c:raw)if(c>='a'&&c<='z')c=char(c-32);
        S text(raw);
        if(text.starts_with("\xEF\xBB\xBF"))text.remove_prefix(3);
        bool enabled=true,configured=false;
        while(!text.empty()){
            auto newline=text.find('\n');
            S row=text.substr(0,newline);
            text.remove_prefix(newline==S::npos?text.size():newline+1);
            row=trim(row.substr(0,row.find('#')));
            if(row.empty()||(row.front()=='['&&row.back()==']'))continue;
            auto eq=row.find('=');
            if(eq==S::npos)return false;
            auto name=trim(row.substr(0,eq)),values=trim(row.substr(eq+1));
            if(name=="ENABLED"){
                if(values=="0"||values=="OFF"||values=="NO"||values=="FALSE")enabled=false;
                else if(values=="1"||values=="ON"||values=="YES"||values=="TRUE")enabled=true;
                else return false;
                continue;
            }
            u32 bit=name=="A"?select:name=="B"?back:name=="DPADUP"?up:name=="DPADDOWN"?down:
                name=="DPADLEFT"?left:name=="DPADRIGHT"?right:0;
            if(!bit){
                if(name=="X"||name=="Y"||name=="MENU"||name=="VIEW"||name=="SPRINT"||
                   name.starts_with("MOVE")||name.starts_with("LOOK")||name=="FOCUS"||
                   name=="LB"||name=="RB"||name=="LS"||name=="RS"||name=="LT"||name=="RT")configured=true;
                continue;
            }
            configured=true;
            if(values.empty()||values=="NONE"||values=="UNBOUND"||values=="OFF")continue;
            for(;;){
                auto comma=values.find(',');
                auto k=vk(trim(values.substr(0,comma)));
                if(!k)return false;
                // ReShade can report the generic VK_SHIFT rather than a side.
                if(k==VK_SHIFT){result[VK_SHIFT]|=bit;result[VK_LSHIFT]|=bit;result[VK_RSHIFT]|=bit;}
                else result[k]|=bit;
                if(comma==S::npos)break;
                values.remove_prefix(comma+1);
            }
        }
        if(!enabled)result={};
        else if(!configured)return false;
        return true;
    }
    void refresh(ULONGLONG now) noexcept {
        if(now<nextRead)return;
        nextRead=now+400;
        try{
            if(env(L"LARP_MNK")==L"0"){keys={};return;}
            if(path.empty())path=locate();
            WIN32_FILE_ATTRIBUTE_DATA attr{};
            if(path.empty()||!GetFileAttributesExW(path.c_str(),GetFileExInfoStandard,&attr)||
                (attr.dwFileAttributes&(FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT))||
                attr.nFileSizeHigh||!attr.nFileSizeLow||attr.nFileSizeLow>65536)return;
            ULONGLONG version=(ULONGLONG(attr.ftLastWriteTime.dwHighDateTime)<<32)|attr.ftLastWriteTime.dwLowDateTime;
            if(version==stamp&&attr.nFileSizeLow==length)return;
            std::ifstream in(std::filesystem::path(path),std::ios::binary);
            std::string bytes(attr.nFileSizeLow,'\0');
            if(!in.read(bytes.data(),bytes.size())||in.peek()!=EOF||bytes.find('\0')!=std::string::npos)return;
            Map candidate{};
            if(!parse(bytes,candidate))return;
            keys=candidate;stamp=version;length=attr.nFileSizeLow;
        }catch(...){/* keep last valid snapshot */}
    }
};
static PhoneBindings phoneBindings;
// Hold the *action*, not the whole game input frame. Keep reading the
// original physical source across WEB -> OFF until it actually goes up.
struct BackLatch {
    u32 key=0;
    SDL_JoystickID pad=0;
    ULONGLONG until=0;
    void start(HWND w,u32 k,SDL_JoystickID id){
        if(!until)until=GetTickCount64()+1800;
        if(k)key=k;
        if(id)pad=id;
        deck->message(reinterpret_cast<uintptr_t>(w),WM_APP+25,1,0);
    }
    void update(HWND w,api::effect_runtime* rt,const BrowserPad::Sample& s){
        if(!until)return;
        if(key && (!rt->is_key_down(key)||rt->is_key_released(key)))key=0;
        if(pad && (s.id!=pad || !(s.bits&PhoneBindings::back)))pad=0;
        if((!key&&!pad)||GetTickCount64()>=until){
            deck->message(reinterpret_cast<uintptr_t>(w),WM_APP+25,2,0);
            *this={};
        }
    }
};
static BackLatch exitKey;
// A short tap can begin and end between two presents. Only a recent
// foreground OFF frame can disambiguate its release from a key already
// held on the native grid. Never synthesize input or sample text.
struct GridBack {
    std::array<bool,256> up{};
    ULONGLONG until=0;
    void sample(api::effect_runtime* rt){
        const auto now=GetTickCount64();
        phoneBindings.refresh(now);
        for(u32 k=VK_TAB;k<255;++k)
            up[k]=phoneBindings.keys[k]==PhoneBindings::back &&
                k!=PhoneBindings::wheelUp && k!=PhoneBindings::wheelDown && !rt->is_key_down(k);
        until=now+120;
    }
};
static GridBack gridBack;

static void check_focus(HWND hwnd){
    if(!hwnd || !deck)return;
    const bool bg=GetForegroundWindow()!=hwnd || IsIconic(hwnd);
    if(game==hwnd && bg==background)return;
    game=hwnd;background=bg;
    webPad.clear();
    deck->message(reinterpret_cast<uintptr_t>(hwnd),bg?WM_KILLFOCUS:WM_SETFOCUS,0,0);
    held.fill(false);
    preFocus.fill(false);
    textKeys={};
    exitKey={};
    gridBack.until=0;
    prime=!bg;
    if(verbose)fprintf(stderr,"IFD-QA: %s epoch=%llu repeat=%llu repainted=%llu painted=%llu skips=%llu misses=%llu mode=%u\n",
        bg?"blur":"focus",epoch.load(),repeats,repairs,painted,skips,misses,deck->mode());
}
static bool create(api::device* d,Slot& s) {
    if(!s.completion.handle && !d->create_fence(0,api::fence_flags::none,&s.completion))return false;
    if(!s.read.handle && !d->create_resource({Crop,api::memory_heap::readback,usage::copy_dest},nullptr,usage::copy_dest,&s.read)) return false;
    return s.write.handle || d->create_resource({Full,api::memory_heap::upload,usage::copy_source},nullptr,usage::cpu_access,&s.write);
}
static void init(api::device* d) {
    if(d->get_api()!=api::device_api::d3d12) return;
    std::lock_guard lock(guard);
    if(dev)return;
    auto* a=iFruitDeckV2();
    if(!a || a->version!=2)return;
    dev=d;deck=a;
    verbose=GetEnvironmentVariableW(L"PD_TRACE",nullptr,0)!=0;
    if(verbose) fprintf(stderr,"IFD-QA: public ReShade API=%d D3D12, Deck=%u\n",RESHADE_API_VERSION,a->version);
}
static void finish(api::device* d){
    std::lock_guard lock(guard);
    if(dev!=d)return;
    webPad.clear();
    for(auto& s:ring){
        if(s.queue)s.queue->Release();
        if(s.completion.handle)d->destroy_fence(s.completion);
        if(s.read.handle)d->destroy_resource(s.read);
        if(s.write.handle)d->destroy_resource(s.write);
        s={};
    }
    pending=0;
    // Do not carry timing across device lifetimes.
    firstGridAt=0;firstGridKey=0;
    dev=nullptr;deck=nullptr;game=nullptr;background=false;
}
// Do not wait, map or reuse a slot until its *own queue* has passed our fence.
// VODKA retires the allocator/list together after completion. For other submit
// threads, wait for retirement before issuing the fence. No GPU wait on a worker.
static void execute(api::command_queue* q,api::command_list* l){
    if(!pending.load(std::memory_order_relaxed)) return;
    std::lock_guard lock(guard);
    for(auto& s:ring)if(s.key && s.owner==l && !s.retired){
        // ReShade reports execute BEFORE the native submit. Keep the actual
        // submit queue alive; never call a different queue's immediate list.
        auto* native=reinterpret_cast<ID3D12CommandQueue*>(q->get_native());
        if(!native)continue;
        native->AddRef();
        if(s.queue)s.queue->Release();
        s.queue=native;s.submitter=GetCurrentThreadId();s.ticket=0;
    }
}
// guard is held. Reset is proof of submission here, NOT GPU completion.
// Never signal from execute(): its callback runs before ExecuteCommandLists.
static void issue(Slot& s){
    if(!s.key || !s.queue || s.ticket || !s.completion.handle)return;
    const auto next=++serial;
    if(SUCCEEDED(s.queue->Signal(reinterpret_cast<ID3D12Fence*>(s.completion.handle),next))){
        s.ticket=next;
        if(verbose && (next<=4 || next%600==0))
            fprintf(stderr,"IFD-QA: copy ticket=%llu retired=%d\n",next,int(s.retired));
    }else if(verbose && (next<=4 || next%240==0))
        fprintf(stderr,"IFD-QA: copy signal failed\n");
}
// Nonblocking. Only a completed per-slot fence permits mapping and recycling.
static void collect_ready(bool beforeDraw){
    if(!pending.load(std::memory_order_relaxed))return;
    const auto now=epoch.load();
    for(auto& s:ring){
        if(!s.key || !s.queue || !s.ticket)continue;
        // A second phone pass can follow a completed sample before Present.
        // Read it once, but keep the slot as a duplicate marker until Present.
        const bool samePass=beforeDraw && s.frame>=now;
        if(samePass && (!s.sample || s.frame!=now))continue;
        const auto done=dev->get_completed_fence_value(s.completion);
        if(done==UINT64_MAX || done<s.ticket)continue;
        void* ptr=nullptr;
        if(s.sample && dev->map_buffer_region(s.read,0,Crop,api::map_access::read_only,&ptr)){
            const bool inactive=verbose && !deck->mode();
            deck->observe(s.key,s.frame,static_cast<uint8_t*>(ptr),Crop);
            dev->unmap_buffer_region(s.read);
            s.sample=false;
            ++observed;
            if(inactive && deck->mode()==1){
                firstGridAt=s.sampledAt;firstGridKey=s.key;
                fprintf(stderr,"IFD-QA: grid-ready age=%llu elapsed_ms=%llu beforeDraw=%d\n",
                    now-s.frame,GetTickCount64()-s.sampledAt,int(beforeDraw));
            }
            if(verbose && (observed<6 || observed%240==0))fprintf(stderr,"IFD-QA: completed=%llu age=%llu mode=%u draws=%llu skips=%llu\n",observed,epoch.load()-s.frame,deck->mode(),painted,skips);
        }
        if(samePass)continue;
        s.queue->Release();
        s.key=0;s.owner=nullptr;s.queue=nullptr;--pending;
    }
}
static void reset(api::command_list* l){
    if(!pending.load(std::memory_order_relaxed))return;
    std::lock_guard lock(guard);
    for(auto& s:ring)if(s.key && s.owner==l && !s.retired){
        s.retired=true;
        if(!s.queue){s.owner=nullptr;s.key=0;--pending;} // abandoned command list
        else if(dev && deck)issue(s); // Already submitted; do not wait for Present.
    }
}
static void present(api::command_queue* q,api::swapchain*,const api::rect*,const api::rect*,u32,const api::rect*) {
    std::lock_guard lock(guard);
    if(q->get_device()!=dev || !deck) return;
    ++epoch; // Count only our device, never advance halfway through a phone pass.
    check_focus(game);
    if(!pending.load(std::memory_order_relaxed)) return;
    for(auto& s:ring){
        if(!s.key || !s.queue || s.ticket)continue;
        if(s.retired || s.submitter==GetCurrentThreadId())issue(s);
    }
    collect_ready(false);
}
// Called after the application's barrier. Reject unrelated resources even
// if they contain something which resembles a phone. Require RT -> generic read
// (both SRV and COPY_SOURCE), one mip/slice/sample, the RC6.2 format and geometry.
static void changed(api::command_list* cmd,u32 n,const api::resource* r,const usage* pre,const usage* post){
    for(u32 i=0;i<n;++i){
        if(!r[i].handle || pre[i]!=usage::render_target || (post[i]&usage::copy_source)==usage::undefined ||
          (post[i]&usage::shader_resource)==usage::undefined) continue;
        auto* d=cmd->get_device();
        if(d->get_api()!=api::device_api::d3d12) continue;
        const auto desc=d->get_resource_desc(r[i]);
        if(desc.type!=api::resource_type::texture_2d || desc.texture.width!=W || desc.texture.height!=H ||
            desc.texture.format!=api::format::r8g8b8a8_unorm_srgb || desc.texture.samples!=1 ||
            desc.texture.depth_or_layers!=1 || desc.texture.levels!=1) continue;
        auto* base=reinterpret_cast<ID3D12GraphicsCommandList*>(cmd->get_native());
        if(!base || base->GetType()!=D3D12_COMMAND_LIST_TYPE_DIRECT) continue;
        auto* tex=reinterpret_cast<ID3D12Resource*>(r[i].handle);
        if(tex->GetDesc().Flags&D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS)continue;
        std::lock_guard lock(guard);
        if(dev!=d || !deck) continue;
        check_focus(game);
        // Catch a completed readback between Present and this phone pass.
        // The bridge still validates the grid. Never replay a cached wallpaper.
        if(pending.load(std::memory_order_relaxed) && !deck->mode())collect_ready(true);
        auto frame=epoch.load();
        bool duplicate=false;
        Slot* free=nullptr;
        for(auto& c:ring){
            if(c.frame==frame && c.key==r[i].handle)duplicate=true;
            if(!c.key && !free)free=&c;
        }
        // A Present is not a render pass. If the title has rendered over the
        // phone again before Present, redraw it. Sample the original only once.
        if(duplicate){
            if(!deck->mode())continue;
            ++repeats;
        }
        if(!free || !create(d,*free)){
            ++skips;
            if(verbose && (skips==1 || skips%240==0)){
                u32 submitted=0,signaled=0,retired=0;
                for(auto& t:ring)if(t.key){submitted+=t.queue!=nullptr;signaled+=t.ticket!=0;retired+=t.retired;}
                fprintf(stderr,"IFD-QA: slots busy=%u submitted=%u signaled=%u retired=%u\n",
                    pending.load(),submitted,signaled,retired);
            }
            continue;
        }
        auto& s=*free;
        s.owner=cmd;s.frame=frame;s.key=r[i].handle;s.queue=nullptr;s.ticket=0;s.retired=false;
        ++pending;
        s.sample=!duplicate;
        if(verbose)s.sampledAt=GetTickCount64();
        if(s.sample)cmd->copy_texture_to_buffer(r[i],0,&crop,s.read,0,W,Rows);
        const auto mode=deck->mode();
        if(!mode)continue;
        const u32 height=(mode==3 ? H : Rows), len=W*height*4;
        void* ptr=nullptr;
        if(!d->map_buffer_region(s.write,0,len,api::map_access::write_only,&ptr)){++misses;continue;}
        const bool ok=deck->paint(s.key,frame,static_cast<uint8_t*>(ptr),len)!=0;
        d->unmap_buffer_region(s.write);
        if(!ok){++misses;continue;}
        // Work only on the game's existing render target. Restore the exact
        // GENERIC_READ layout before any later phone sampling takes place.
        ID3D12GraphicsCommandList7* list=nullptr;
        if(FAILED(base->QueryInterface(IID_PPV_ARGS(&list)))){++misses;continue;}
        D3D12_TEXTURE_BARRIER t{};
        t.SyncBefore=D3D12_BARRIER_SYNC_ALL;t.SyncAfter=D3D12_BARRIER_SYNC_COPY;
        t.AccessBefore=D3D12_BARRIER_ACCESS_COMMON;t.AccessAfter=D3D12_BARRIER_ACCESS_COPY_DEST;
        t.LayoutBefore=D3D12_BARRIER_LAYOUT_GENERIC_READ;t.LayoutAfter=D3D12_BARRIER_LAYOUT_COPY_DEST;
        t.pResource=tex;t.Subresources.IndexOrFirstMipLevel=0;
        D3D12_BARRIER_GROUP g{};g.Type=D3D12_BARRIER_TYPE_TEXTURE;g.NumBarriers=1;g.pTextureBarriers=&t;
        list->Barrier(1,&g);
        cmd->copy_buffer_to_texture(s.write,0,W,height,r[i],0,mode==3?nullptr:&crop);
        std::swap(t.SyncBefore,t.SyncAfter);std::swap(t.AccessBefore,t.AccessAfter);std::swap(t.LayoutBefore,t.LayoutAfter);
        list->Barrier(1,&g);list->Release();
        ++painted;
        if(verbose && mode==1 && firstGridAt && firstGridKey==s.key){
            fprintf(stderr,"IFD-QA: grid-first-draw sample_to_record_ms=%llu\n",GetTickCount64()-firstGridAt);
            firstGridAt=0;firstGridKey=0;
        }
        if(duplicate){
            ++repairs;
            if(verbose && (repairs<=8 || repairs%120==0))
                fprintf(stderr,"IFD-QA: repeat painted=%llu mode=%u bg=%d\n",repairs,mode,int(background));
        }
        if(verbose && (painted<=2 || painted%240==0))fprintf(stderr,"IFD-QA: paint %ux%u mode=%u frames=%llu\n",W,height,mode,painted);
    }
}
// Process the foreground game's own input only while RC6 identifies the
// phone. Nothing is drawn in the overlay. No OS-wide input APIs, no injection.
// The menu SDK exposes a thread-safe flag. The overlay and script clocks
// need not coincide. Consult it before any render-frame keyboard sampling.
static bool TrainerOpen(){
    struct Ext {u32 size;uint16_t major,minor;FARPROC entries[6];int32_t (*isOpen)();};
    using Get=const Ext* (*)();
    HMODULE menu=nullptr;
    if(!GetModuleHandleExW(0,L"vise-menu.asi",&menu))return false;
    auto get=reinterpret_cast<Get>(GetProcAddress(menu,"vise_menu_get_ext_v1"));
    const auto* ext=get?get():nullptr;
    const bool open=ext && ext->major==1 && ext->size>=sizeof(Ext) && ext->isOpen && ext->isOpen()!=0;
    FreeLibrary(menu);
    return open;
}
static void inputs(api::effect_runtime* rt) {
    std::lock_guard lock(guard);
    if(!deck || rt->get_device()!=dev)return;
    // ReShade 6.8, InputProcessing=1 checks the per-device capture flags
    // after this callback. Only add requests; do not clear another UI's.
    auto capture=[&](bool keyboard){
        auto& io=ImGui::GetIO();
        io.WantCaptureMouse=true;
        if(keyboard)io.WantCaptureKeyboard=true;
        rt->block_input_next_frame();
    };
    const auto hwnd=static_cast<HWND>(rt->get_hwnd());
    check_focus(hwnd);
    const u32 before=hwnd && !background ? deck->mode() : 0;
    const auto backUntil=std::exchange(gridBack.until,ULONGLONG{0});
    // A VISE overlay can be open before a phone exists. Yield BEFORE
    // sampling the back latch, bindings or SDL. Never synthesize a pulse.
    static bool yielded=false;
    const bool foreground=hwnd && !background;
    const bool vise=foreground && TrainerOpen();
    const u32 state=foreground ? deck->message(reinterpret_cast<uintptr_t>(hwnd),WM_APP+26,vise?1:0,0) : 0;
    static u32 last=~0u;
    if(verbose && foreground && last!=(state|(vise?32u:0u))){
        last=state|(vise?32u:0u);
        static const char* const windows[]={"absent","hidden","hud","menu"};
        static const char* const masks[]={"idle","submitted","unavailable","call-error"};
        char note[160];
        std::snprintf(note,sizeof(note),"iFruitDeck N73: WorldSmith=%s VISE=%u yield=%u phone mask=%s",
            windows[(state>>1)&3],unsigned(vise),state&1,masks[(state>>3)&3]);
        reshade::log::message(reshade::log::level::info,note);
    }
    if(state&1){
        if(verbose && !yielded)reshade::log::message(reshade::log::level::info,"iFruitDeck: trainer owns input");
        yielded=true;
        exitKey={};gridBack={};webPad.clear();textKeys={};
        held.fill(false);preFocus.fill(false);
        return;
    }
    if(yielded){
        if(verbose)reshade::log::message(reshade::log::level::info,"iFruitDeck: trainer released input");
        yielded=false;prime=before!=0;
    }
    if(!before){
        if(hwnd && !background){
            exitKey.update(hwnd,rt,exitKey.pad?webPad.read(0):BrowserPad::Sample{});
            if(!exitKey.until && !prime &&
               deck->message(reinterpret_cast<uintptr_t>(hwnd),WM_APP+27,0,0))gridBack.sample(rt);
            held.fill(false);preFocus.fill(false);prime=false;
        }else exitKey={};
        if(!exitKey.pad)webPad.clear();
        textKeys={};return;
    }
    if(before!=3){exitKey={};webPad.clear();textKeys={};return;}
    auto msg=[&](u32 m,uintptr_t k,intptr_t l=0){return deck->message(reinterpret_cast<uintptr_t>(hwnd),m,k,l);};
    auto cancel=[&](u32 down){
        // Arm before the synchronous Rust back() can switch to the grid.
        exitKey.start(hwnd,down,0);
        msg(WM_KEYDOWN,VK_ESCAPE); // internal cancel action, not an OS key
        if(deck->mode())capture(true);
    };
    // A native tile selection already consumed Select. Ignore it through key-up.
    const u32 route=before==3 ? msg(WM_APP+24,0) : 0;
    if(route==2){
        // Foreground host menu owns input. Do not turn a held/released
        // key or pending phone action into a click when the menu closes.
        msg(WM_APP+23,1);
        if(before==3)msg(WM_LBUTTONUP,0);
        webPad.clear();textKeys={};
        held.fill(false);
        for(u32 k=1;k<255;++k)preFocus[k]=rt->is_key_down(k);
        prime=false;
        return;
    }
    const bool opening=before==3 && msg(WM_APP+22,0);
    if(prime || opening){
        webPad.clear();
        
        // Ignore the click/key used to return to the game, including its
        // release on a later frame. Don't route a buffered character either.
        for(u32 k=1;k<255;++k){
            preFocus[k]=rt->is_key_down(k);
        }
        textKeys={};
        // Only a new, unambiguous keyboard B edge may cancel a native
        // opening. An isolated release needs a recent matching grid sample.
        const bool freshTile=opening && !prime && !msg(WM_APP+21,0);
        if(freshTile){
            bool modified=ImGui::GetIO().KeyCtrl || ImGui::GetIO().KeyAlt;
            for(u32 k:{VK_CONTROL,VK_MENU,VK_LWIN,VK_RWIN})
                modified|=preFocus[k] || rt->is_key_released(k);
            if(!modified){
                phoneBindings.refresh(GetTickCount64());
                for(u32 k=VK_TAB;k<255;++k){
                    if(k==PhoneBindings::wheelUp || k==PhoneBindings::wheelDown)continue;
                    if(phoneBindings.keys[k]!=PhoneBindings::back)continue;
                    const bool tap=!preFocus[k] && backUntil && GetTickCount64()<=backUntil &&
                        gridBack.up[k] && rt->is_key_released(k);
                    if(tap || (preFocus[k] && rt->is_key_pressed(k))){
                        cancel(tap?0:k);
                        return;
                    }
                }
            }
        }
        // A fresh native route already isolated Select. Keep the pointer
        // but do not interrupt movement or pause on this first frame.
        // If the script has not confirmed that yet, stay exclusive.
        if(before>=2)capture(!(before==3 && route==1 && !msg(WM_APP+21,0)));
        prime=false;
        return;
    }
    // Let Windows manage its own Alt shortcuts. Never turn Alt+Tab into Tab
    // on a web page. The overlay callback cannot retroactively release a key.
    if(rt->is_key_down(VK_MENU)){
        if(before==3)msg(WM_APP+23,1);
        webPad.clear();textKeys={};return;
    }
    // A quick tap can be released before we see a "down" frame. Remember
    // observed presses across mode changes, so release never submits twice.
    std::array<unsigned char,256> events{};
    auto pressed=[&](u32 k){
        if(events[k])return events[k]==2;
        const bool down=rt->is_key_down(k);
        if(preFocus[k]){preFocus[k]=down;held[k]=false;events[k]=1;return false;}
        const bool fresh=!held[k] && (down || rt->is_key_pressed(k) || rt->is_key_released(k));
        held[k]=down;
        events[k]=fresh?2:1;
        return fresh;
    };
    const auto now=GetTickCount64();
    phoneBindings.refresh(now);
    const auto& map=phoneBindings.keys;
    u32 x=0,y=0;int16_t wheel=0;
    rt->get_mouse_cursor_position(&x,&y,&wheel);
    auto actions=[&](){
        u32 bits=0;
        for(u32 key=1;key<255;++key){
            if(!map[key]||key==PhoneBindings::wheelUp||key==PhoneBindings::wheelDown)continue;
            // In web content Backspace is always erase: page focus arrives asynchronously.
            if(key==VK_BACK||key==VK_LBUTTON||key==VK_RBUTTON)continue;
            if(pressed(key))bits|=map[key];
        }
        return bits;
    };
    {
        const auto pad=webPad.read(0);
        exitKey.update(hwnd,rt,pad);
        if(pad.id)msg(WM_APP+25,3);
        const bool padBack=(pad.bits&PhoneBindings::back)!=0;
        if(padBack&&!webPad.backHeld)exitKey.start(hwnd,0,pad.id);
        webPad.backHeld=padBack;
        deck->poll(pad.bits,0,pad.x,pad.y,0,0);
        if(deck->mode()!=3){if(!exitKey.pad)webPad.clear();textKeys={};return;}
        const auto& gui=ImGui::GetIO();
        const bool ctrl=gui.KeyCtrl||rt->is_key_down(VK_CONTROL);
        const bool edit=msg(WM_APP+21,0)!=0;
        const bool alt=gui.KeyAlt||rt->is_key_down(VK_LWIN)||rt->is_key_down(VK_RWIN);
        // Drain mapped edges even while editing so a held modifier cannot
        // trigger a stale select when focus leaves the address field.
        const u32 mapped=actions();
        const bool escape=pressed(VK_ESCAPE);
        const bool abort=escape&&edit;
        const bool clearFocus=abort||alt||rt->is_key_down(VK_LBUTTON)||rt->is_key_down(VK_RBUTTON);
        // A short Ctrl+L may finish between two frames. Only accept its
        // paired key event and never infer a shortcut from printable text.
        bool ctrlL=false,visible=false;
        for(const auto ch:gui.InputQueueCharacters){
            ctrlL|=ch==12;
            visible|=ch>=32 && ch!=127;
        }
        const bool shortAddress=!ctrl && !visible && !clearFocus &&
            !preFocus['L'] && !held['L'] && (ctrlL||rt->is_key_released(VK_CONTROL)) &&
            (rt->is_key_pressed('L')||rt->is_key_released('L'));
        if(clearFocus||!edit||ctrl||shortAddress)textKeys={};
        const bool routing=!edit&&!alt&&!ctrl&&!shortAddress&&!rt->is_key_released(VK_LWIN)&&!rt->is_key_released(VK_RWIN);
        const u32 action=routing?mapped:0;
        // On the game's own render callback, prefer an observed local event.
        // Cancel the pending semantic edge even if a modifier or editor consumed
        // the key. No Backspace release should ever close the browser.
        const bool local=!routing || mapped || pad.bits || visible || escape ||
            rt->is_key_down(VK_ESCAPE)||rt->is_key_released(VK_ESCAPE)||
            rt->is_key_down(VK_BACK)||rt->is_key_released(VK_BACK)||
            rt->is_key_pressed(VK_BACK)||rt->is_key_down(VK_RBUTTON)||
            rt->is_key_down(VK_LBUTTON)||rt->is_key_released(VK_CONTROL)||
            rt->is_key_released(VK_MENU);
        if(msg(WM_APP+23,local?1:0)){
            textKeys={};
            if(deck->mode()==3)capture(true);
            return;
        }
        if(action&PhoneBindings::back){
            // Swallow the same held key on the following PICK frame.
            u32 down=0;
            for(u32 k=1;k<255;k++)if(k!=VK_BACK && (map[k]&PhoneBindings::back)&&held[k]){
                preFocus[k]=true;
                down=k;
            }
            cancel(down);
            return;
        }
        // While native menu actions are isolated the browser owns the
        // pointer, not the movement keys. Guard the mouse even before the
        // first click. A held Ctrl alone is not a browser shortcut.
        const bool shareKeyboard=route==1 && !edit && !shortAddress;
        capture(!shareKeyboard);
        if(action&PhoneBindings::select)msg(WM_KEYDOWN,VK_RETURN);
        else if(action&PhoneBindings::up)msg(WM_KEYDOWN,VK_UP);
        else if(action&PhoneBindings::down)msg(WM_KEYDOWN,VK_DOWN);
        else if(action&PhoneBindings::left)msg(WM_KEYDOWN,VK_LEFT);
        else if(action&PhoneBindings::right)msg(WM_KEYDOWN,VK_RIGHT);
        // A short Win+Space can start and finish between two input polls.
        // Consume only its space, not the next character in the same batch.
        const bool layoutSpace=(rt->is_key_released(VK_LWIN)||rt->is_key_released(VK_RWIN)) &&
            (rt->is_key_released(VK_SPACE)||rt->is_key_pressed(VK_SPACE)||rt->is_key_down(VK_SPACE));
        if(layoutSpace && textKeys.vk==VK_SPACE)textKeys.vk=0;
        bool skipSpace=layoutSpace;
        bool translated=false;
        if(!ctrl&&!alt&&!abort&&!action&&(edit||route!=1)){
            // The title can dispatch ANSI WM_CHAR. ReShade widens each byte
            // to a code unit, e.g. E9 F6 F3 instead of U+0439 U+0446 U+0443.
            // Decode only the Russian alphabet on the game window's RU
            // layout. Full UTF-16, other layouts and the clipboard bypass it.
            HKL layout=nullptr;
            if(visible){
                const auto tid=GetWindowThreadProcessId(hwnd,nullptr);
                if(tid)layout=GetKeyboardLayout(tid);
            }
            const bool ru=LOWORD(reinterpret_cast<uintptr_t>(layout))==0x0419;
            for(const auto ch:gui.InputQueueCharacters){
                if(ch>=32 && ch!=127){
                    if(skipSpace && ch==32){skipSpace=false;continue;}
                    u32 value=ch;
                    if(ru){
                        if(ch>=0xc0 && ch<=0xff)value=0x0410+(ch-0xc0);
                        else if(ch==0xa8)value=0x0401;
                        else if(ch==0xb8)value=0x0451;
                    }
                    // A held gameplay key may repeat into a newly focused
                    // input via the translated queue as well as pressed().
                    // Match the decoded letter on this window's layout only.
                    // Do not drop the whole batch or infer an IME composition.
                    if(edit && layout && ((value>='A' && value<='Z') ||
                       (value>='a' && value<='z') || (ru && value>=0x0400 && value<=0x04ff))){
                        const SHORT key=VkKeyScanExW(WCHAR(value),layout);
                        const u32 vk=LOBYTE(key);
                        if(key!=-1 && HIBYTE(key)<=1 && vk>='A' && vk<='Z' &&
                           preFocus[vk] && rt->is_key_down(vk) && !rt->is_key_pressed(vk))continue;
                    }
                    msg(WM_CHAR,value);
                    translated=true;
                }
            }
        }
        // Prefer Unicode from the message pump. Only if the translated queue
        // stays empty, use the game's own layout for an unambiguous single tap.
        // Never translate global keys or consume a Windows dead-key sequence.
        if(textKeys.vk&&!translated&&now-textKeys.pendingAt<200){
            BYTE state[256]={};
            state[textKeys.vk]=0x80;
            state[VK_SHIFT]=textKeys.shift?0x80:0;
            state[VK_CAPITAL]=BYTE(GetKeyState(VK_CAPITAL)&1);
            WCHAR chars[4]={};
            const auto code=MapVirtualKeyExW(textKeys.vk,MAPVK_VK_TO_VSC,textKeys.layout);
            int n=ToUnicodeEx(textKeys.vk,code,state,chars,4,0x04,textKeys.layout);
            if(n==1 && chars[0]>=32 && chars[0]!=127)msg(WM_CHAR,chars[0]);
        }
        textKeys.vk=0;
        const auto printable=[](u32 vk){
            return vk==VK_SPACE||(vk>='0'&&vk<='9')||(vk>='A'&&vk<='Z')||
                (vk>=VK_NUMPAD0&&vk<=VK_DIVIDE)||(vk>=VK_OEM_1&&vk<=VK_OEM_3)||
                (vk>=VK_OEM_4&&vk<=VK_OEM_8)||vk==VK_OEM_102;
        };
        if(edit||ctrl||shortAddress){
            u32 candidate=0,count=0;
            for(u32 vk=VK_SPACE;vk<=VK_OEM_102;vk++){
                if(!printable(vk))continue;
                if(pressed(vk) && !(layoutSpace && vk==VK_SPACE)){candidate=vk;++count;}
            }
            if(count==1&&!clearFocus){
                if(shortAddress){
                    if(candidate=='L')msg(WM_APP+20,'L');
                }else if(ctrl){
                    switch(candidate){
                        case 'A':case 'C':case 'V':case 'X':case 'Z':case 'Y':case 'L':case 'T':
                            if(shareKeyboard)capture(true);
                            msg(WM_APP+20,candidate);break;
                    }
                }else if(!translated&&!rt->is_key_down(VK_BACK)&&!rt->is_key_down(VK_RETURN)){
                    const auto tid=GetWindowThreadProcessId(hwnd,nullptr);
                    if(tid){
                        textKeys.layout=GetKeyboardLayout(tid);
                        textKeys.shift=rt->is_key_down(VK_SHIFT)||rt->is_key_down(VK_LSHIFT)||rt->is_key_down(VK_RSHIFT);
                        textKeys.pendingAt=now;
                        if(textKeys.layout)textKeys.vk=candidate;
                    }
                }
            }
        }else{
            // A release from a key held before the editor gained focus is
            // not a new text tap. Do not retain text outside an editor.
            for(u32 vk=VK_SPACE;vk<=VK_OEM_102;vk++){
                if(printable(vk)&&!map[vk]){
                    preFocus[vk]=rt->is_key_down(vk);
                    held[vk]=false;
                }
            }
        }
        if(abort){msg(WM_KEYDOWN,VK_ESCAPE);return;}
        if(alt)return;
        const bool back=pressed(VK_BACK);
        if(back){
            msg(WM_KEYDOWN,VK_BACK);
            textKeys.repeatAt=now+410;
        }else if(!held[VK_BACK]||!edit){
            textKeys.repeatAt=0;
        }else if(textKeys.repeatAt&&now>=textKeys.repeatAt){
            msg(WM_KEYDOWN,VK_BACK,1LL<<30);
            textKeys.repeatAt=now+48;
        }
        for(u32 key: {VK_LEFT,VK_RIGHT,VK_UP,VK_DOWN,VK_RETURN,VK_HOME,VK_DELETE,VK_TAB,VK_PRIOR,VK_NEXT}){
            if(!edit&&(map[key]||key==VK_LEFT||key==VK_RIGHT||key==VK_UP||key==VK_DOWN||key==VK_RETURN))continue;
            if(pressed(key))msg(WM_KEYDOWN,key);
        }
        if(x<32768 && y<32768)msg(WM_MOUSEMOVE,0,MAKELPARAM(x,y));
        if(wheel)msg(WM_MOUSEWHEEL,MAKEWPARAM(0,int(wheel)*WHEEL_DELTA));
        // A mapped Select normally emits Return (an immediate click pair).
        // Keep physical LMB down until release even if it is also Select.
        if(pressed(VK_LBUTTON))msg(WM_LBUTTONDOWN,0);
        if(!preFocus[VK_LBUTTON] && (rt->is_mouse_button_released(0)||rt->is_key_released(VK_LBUTTON)))msg(WM_LBUTTONUP,0);
        if(pressed(VK_RBUTTON))msg(WM_RBUTTONDOWN,0);
    }
}
}
extern "C" __declspec(dllexport) bool AddonInit(HMODULE self,HMODULE host){
    if(!reshade::register_addon(self,host))return false;
    reshade::register_event<event::init_device>(init);
    reshade::register_event<event::destroy_device>(finish);
    reshade::register_event<event::barrier>(changed);
    reshade::register_event<event::reset_command_list>(reset);
    reshade::register_event<event::destroy_command_list>(reset);
    reshade::register_event<event::execute_command_list>(execute);
    reshade::register_event<event::present>(present);
    reshade::register_event<event::reshade_overlay>(inputs);
    return true;
}
extern "C" __declspec(dllexport) void AddonUninit(HMODULE self,HMODULE host) {
    reshade::unregister_addon(self,host);
}
