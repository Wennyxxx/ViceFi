//! iFruitDeck | Windows x64, VODKA bridge ABI 2. No injection or title memory access.
//! The source-side bridge passes its own completed GPU pixels and game input.
//! This DLL lives under mods/ and is optional. No work occurs in DllMain.
use std::cell::RefCell;

use std::path::PathBuf;

use std::sync::{
    Arc, LazyLock, Mutex, OnceLock,
    atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::Relaxed},

};
use std::time::Instant;
const W: usize = 512;
const H: usize = 1024;
const LEN: usize = W * H * 4;
const TOP: usize = 308;
const CROP: usize = W * 624 * 4;
const ICON: usize = 104 * 104 * 4;
const CAPTION: usize = 256 * 76 * 4;
const CARD: usize = 384 * 192 * 4;
const OFF: u32 = 0;
const GRID: u32 = 1;
const PICK: u32 = 2;
const WEB: u32 = 3;
const A: u32 = 4;
const B: u32 = 8;
const X: u32 = 16;
const Y: u32 = 32;
const UP: u32 = 64;
const DOWN: u32 = 128;
const LEFT: u32 = 256;
const RIGHT: u32 = 512;
const LB: u32 = 1024;
const RB: u32 = 2048;
#[repr(C)]
pub struct Api {
    version: u32,
    mode: extern "system" fn() -> u32,
    observe: extern "system" fn(usize, u64, *const u8, usize),
    paint: extern "system" fn(usize, u64, *mut u8, usize) -> u32,
    message: extern "system" fn(usize, u32, usize, isize) -> u32,
    poll: extern "system" fn(u32, u32, f32, f32, f32, f32) -> u32,
}
static API: Api = Api {
    version: 2,
    mode,
    observe,
    paint,
    message,
    poll,
};
struct App {
    path: PathBuf,
    art: Vec<u8>,
}
static APP: OnceLock<App> = OnceLock::new();
// The Full provider needs time for CLR startup and the first script tick.
// Never display the one-item fallback while this bootstrap is in progress.
static STARTUP_UNTIL:AtomicU64=AtomicU64::new(0);
// In-memory startup reason; no file, address or personal data.
static HOME_STATUS:AtomicU64=AtomicU64::new(1);
#[unsafe(no_mangle)]
pub extern "system" fn DeckHomeStatus()->i32 {
    if native_home(){0}else{HOME_STATUS.load(Acquire) as i32}
}
static TRACE: AtomicBool = AtomicBool::new(false);
static ORIGIN: LazyLock<Instant> = LazyLock::new(Instant::now);
fn ms() -> u64 {
    ORIGIN.elapsed().as_millis() as u64 + 1
}
fn trace(event: &str) {
    if TRACE.load(Relaxed) {
        eprintln!("iFruitDeck: t={} {event}", ms())
    }
}
// The launcher can put this DLL in VodkaRoot\mods, outside the build tree.
// Resolve from the loaded module itself, never from cwd, the launcher environment,
// or an unrelated second installation next to the executable.
#[cfg(windows)]
fn browser_dir() -> Option<PathBuf> {
    use std::os::windows::ffi::OsStringExt;
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetModuleHandleExW(flags: u32, address: *const u16, module: *mut usize) -> i32;
        fn GetModuleFileNameW(module: usize, buffer: *mut u16, count: u32) -> u32;
    }
    const FROM_ADDRESS: u32 = 4;
    const UNCHANGED_REFCOUNT: u32 = 2;
    let mut handle = 0usize;
    // SAFETY: this function is executing in the requested module, which remains
    // loaded throughout the call. With FROM_ADDRESS the pointer is not a string.
    let address = browser_dir as *const () as *const u16;
    if unsafe { GetModuleHandleExW(FROM_ADDRESS | UNCHANGED_REFCOUNT, address, &mut handle) } == 0
        || handle == 0
    {
        return None;
    }
    let mut buffer = vec![0u16; 32768];
    // SAFETY: the buffer stays writable and its length is in UTF-16 units.
    let size = unsafe { GetModuleFileNameW(handle, buffer.as_mut_ptr(), buffer.len() as u32) } as usize;
    if size == 0 || size >= buffer.len() {
        return None;
    }
    let module = PathBuf::from(std::ffi::OsString::from_wide(&buffer[..size]));
    if !module.is_absolute() {
        return None;
    }
    Some(module.parent()?.join("iFruitDeck").join("Browser"))
}
// Two mutually exclusive owners: the verified local core, or an active
// VISE/ViceHook runtime. Never write into a shared scripts/plugins folder.
static SHARED:AtomicBool=AtomicBool::new(false);
const RGBA_LEN:usize=256*256*4;
#[unsafe(no_mangle)]
pub extern "system" fn DeckUseRgba()->i32 {SHARED.load(Acquire) as i32}
#[unsafe(no_mangle)]
pub extern "system" fn DeckPixels(revision:u32,index:u32,dst:*mut u8,len:usize)->i32{
    if !SHARED.load(Acquire)||len!=RGBA_LEN||dst.is_null(){return 0}
    let Ok(cat)=NATIVE_CAT.try_lock() else{return 0};
    if revision!=cat.revision||index>=cat.count{return 0}
    let Ok(art)=NATIVE_ART.try_lock() else{return 0};
    let Some(img)=art.get(index as usize) else{return 0};
    if img.len()!=len{return 0}
    // SAFETY: the matching Home companion lends a fixed 256x256 RGBA array.
    unsafe{std::ptr::copy_nonoverlapping(img.as_ptr(),dst,len)};
    1
}
static NATIVE_ONLY:AtomicBool=AtomicBool::new(false);
static HOME_ROOT:OnceLock<PathBuf>=OnceLock::new();
static HOST_MENU:AtomicBool=AtomicBool::new(false);
static RENDER_MENU:AtomicU64=AtomicU64::new(0);
static MASK_STATUS:AtomicU32=AtomicU32::new(0);
fn host_menu()->bool { HOST_MENU.load(Acquire) || ms()<RENDER_MENU.load(Acquire) }

// Public Windows C ABI: VISE v0.5.2 core/include/vise/core_runtime.h.
// The bundled dependency is pinned, NOT the runner or the user's game files.
// Start only after the external mods device callback, outside the loader lock.
#[cfg(windows)]
mod portable_home {
    use super::*;
    use std::{fs, path::Path, io::Read, os::windows::{ffi::OsStrExt,fs::{OpenOptionsExt,MetadataExt}}};
    #[link(name="kernel32")]
    unsafe extern "system" {
        fn GetModuleHandleW(name:*const u16)->usize;
        fn GetDriveTypeW(root:*const u16)->u32;
        fn LoadLibraryExW(name:*const u16, file:usize, flags:u32)->usize;
        fn GetProcAddress(module:usize, name:*const u8)->*const std::ffi::c_void;
    }
    #[link(name="crypt32")]
    unsafe extern "system" {
        fn CryptHashCertificate2(alg:*const u16,flags:u32,reserved:*mut std::ffi::c_void,
            bytes:*const u8,len:u32,out:*mut u8,size:*mut u32)->i32;
    }
    fn wide(p:&Path)->Vec<u16>{p.as_os_str().encode_wide().chain([0]).collect()}
    fn loaded()->bool{
        // SAFETY: NUL-terminated constant name. The borrowed handle is never dereferenced.
        unsafe{GetModuleHandleW(wide(Path::new("vise_core.dll")).as_ptr())!=0}
    }
    const PAYLOAD:&[(&str,u64,&str)]=&[
        ("PortableHome.enabled",47,"b62d74d3f4c6df61ab92c8f3c724272ec450c1e8661ed1803079595d85db3494"),
        ("plugins/iFruitDeckHome.asi",154624,"a0dd293ddd4765ea303e22cd09e7c533e5a611ad2a95fbd001435ec2f5a89eb5"),
        ("profiles/1.0.2.1.json",16974,"4716aff968e8541f5920d983673c901961a6a1db96353110e928ff70d6bdfa22"),
        ("profiles/natives.1.0.2.1.json",910645,"2ae5631f14f1c71ba3309ec6371226841128af288c10c6068c3819b2e24e15fd"),
        ("scripts/ifruitdeck/globe.png",13404,"877c6127a0ed15a6bfa665aa66bef2240f66e317f487cbdb3117e7d75d087fd7"),
        ("scripts/ifruitdeck/letter.png",6304,"b2eb09e475445494d492ce2e17137aaeb4f88b007a72f45a470825ad595fc1c5"),
        ("scripts/ifruitdeck/note.png",7618,"520e49829f92ec85686e11e15a6d2643a3f0f29710460fb5514d46253ae166e3"),
        ("scripts/ifruitdeck/paper.png",7214,"939e4f0c1fa11a0efbdc8990f9fd0cad0963f0d1d1505bf86f6d32026460e612"),
        ("scripts/ifruitdeck/play.png",5013,"a3a778571eb1deceb66cb277ac5d5638db6b38ac0a9a09abb068684e302ffd76"),
        ("vise.ini",114,"b25a8c22995b90876ec5297bfd98d38f93cfc9dde4ae44b15f0fc098de01e192"),
        ("vise_core.dll",2317312,"afbe35e73fec3badb83279ea427a3f238a8b8123be813f873d29d0e2810a3a68"),
    ];
    // Reject links, partial installs, unexpected plugins/configurations and
    // extra files. Never trust a checksum list supplied by a browser profile.
    fn ordinary(p:&Path,dir:bool)->bool{
        fs::symlink_metadata(p).is_ok_and(|m|m.file_attributes()&0x400==0 &&
            if dir {m.is_dir()} else {m.is_file()})
    }
    fn exact(f:&Path,len:u64,expected:&str)->Option<fs::File>{
        if !ordinary(f,false){return None}
        let mut file=fs::OpenOptions::new().read(true).share_mode(1).open(f).ok()?;
        if file.metadata().ok()?.len()!=len{return None}
        let mut data=vec![0;len as usize];file.read_exact(&mut data).ok()?;
        let mut hash=[0u8;32];let mut size=32u32;
        // SAFETY: data length is fixed by PAYLOAD. The output buffer and
        // in/out length stay valid for this synchronous Windows API call.
        if unsafe{CryptHashCertificate2(wide(Path::new("SHA256")).as_ptr(),0,std::ptr::null_mut(),
            data.as_ptr(),len as u32,hash.as_mut_ptr(),&mut size)}==0 || size!=32{return None}
        if hash.iter().map(|b|format!("{b:02x}")).collect::<String>()!=expected{return None}
        Some(file)
    }
    fn inspect(root:&Path)->Option<Vec<fs::File>>{
        let drive=root.ancestors().last()?;
        // SAFETY: the absolute volume root has a terminating NUL. Local fixed disk only.
        if !root.is_absolute() || unsafe{GetDriveTypeW(wide(drive).as_ptr())}!=3{return None}
        if !ordinary(root.parent()?,true){return None}
        let dirs=["profiles","plugins","scripts","scripts/ifruitdeck"];
        for dir in ["","profiles","plugins","scripts","scripts/ifruitdeck"]{
            let path=root.join(dir);
            if !ordinary(&path,true){return None}
            for entry in fs::read_dir(path).ok()?{
                let p=entry.ok()?.path();
                let key=p.strip_prefix(root).ok()?.to_str()?.replace('\\',"/");
                if key=="vise.log" && ordinary(&p,false){continue}
                if !dirs.contains(&key.as_str()) && !PAYLOAD.iter().any(|(s,_,_)|*s==key){return None}
            }
        }
        PAYLOAD.iter().map(|(s,n,h)|exact(&root.join(s),*n,h)).collect()
    }
    fn conflict(exe:&Path,mods:&Path)->bool{
        loaded() || [exe,mods,&exe.join("mods")].iter().any(|dir|
            ["vise_core.dll","vise_core.dll.off","vise-bundle.json","vise.ini","ViceHook.dll",
             "xinput1_4.dll","xinput1_4.dll.off","xinput1_4.dll.disabled"].iter()
                .any(|k|dir.join(k).try_exists().unwrap_or(true)))
    }
    pub(super) fn select(app:&App){
        let Some(mods)=app.path.ancestors().nth(3) else{return};
        if let Ok(path)=std::env::current_exe(){
            if let Some(exe)=path.parent(){SHARED.store(conflict(exe,mods),Release);}
        }
    }
    fn shared_home(exe:&Path,root:&Path)->bool{
        if ["xinput1_4.dll.off","xinput1_4.dll.disabled","vise_core.dll.off"]
            .iter().any(|f|exe.join(f).try_exists().unwrap_or(true)){return false}
        let Some((name,len,hash))=PAYLOAD.iter().find(|(n,_,_)|*n=="plugins/iFruitDeckHome.asi") else{return false};
        if !ordinary(root,true)||!ordinary(&root.join("plugins"),true){return false}
        let plugin=root.join(name);
        let Some(_verified)=exact(&plugin,*len,hash) else{return false};
        // Load only our pinned local library. Neither bootstrap a second VISE
        // nor load any external dependency from a guessed installation path.
        let mut local=0usize;
        for _ in 0..120 {
            if loaded(){
                // SAFETY: absolute verified path held read-only. DeckJoinShared
                // is exported by this build and takes its own module handle.
                unsafe{
                    if local==0 {
                        local=LoadLibraryExW(wide(&plugin).as_ptr(),0,0x800);
                        if local==0{return false}
                    }
                    let addr=GetProcAddress(local,c"DeckJoinShared".as_ptr().cast());
                    if addr.is_null(){return false}
                    let join:unsafe extern "system" fn(usize)->i32=std::mem::transmute(addr);
                    match join(local){1=>return true,0=>{},_=>return false}
                }
            }
            // Catalogue worker only. Never stall the render or script thread.
            std::thread::sleep(std::time::Duration::from_millis(100));
        }
        false
    }
    fn start(app:&App)->&'static str{
        let Some(deck)=app.path.parent().and_then(Path::parent) else{return "no external directory"};
        let Some(mods)=deck.parent() else{return "no mods directory"};
        let root=deck.join("Home");
        if !root.join("PortableHome.enabled").is_file(){return "not requested"}
        if std::env::var_os("LARP_NO_MODS").as_deref()==Some(std::ffi::OsStr::new("1")) ||
            std::env::var_os("VISE_ROOT_DIR").is_some(){return "host policy; skipped"}
        let Ok(path)=std::env::current_exe() else{return "unknown host"};
        let Some(exe)=path.parent() else{return "unknown host"};
        if SHARED.load(Acquire){
            return if shared_home(exe,&root) {"requested; waiting for GameUI"}
                else {"shared or disabled host; skipped"}
        }
        if conflict(exe,mods){return "shared or disabled host; skipped"}
        let Some(_verified)=inspect(&root) else{return "incomplete or unexpected private files; skipped"};
        if conflict(exe,mods){return "shared or disabled host; skipped"}
        let file=wide(&root.join("vise_core.dll"));let home=wide(&root);
        // SAFETY: bounded absolute filename and fixed, verified binary.
        // Dependencies only from System32. Never search cwd or PATH.
        // As with FrameSource, retain the module until process exit.
        unsafe {
            let module=LoadLibraryExW(file.as_ptr(),0,0x800);
            if module==0{return "core unavailable"}
            if GetProcAddress(module,c"vise_core_get_gameui_api".as_ptr().cast()).is_null() ||
                GetProcAddress(module,c"vise_core_get_status".as_ptr().cast()).is_null(){return "no GameUI provider"}
            let addr=GetProcAddress(module,c"vise_core_bootstrap".as_ptr().cast());
            if addr.is_null(){return "unsupported core"}
            let boot:unsafe extern "system" fn(*const u16)->i32=std::mem::transmute(addr);
            if boot(home.as_ptr())!=1{return "startup declined"}
        }
        let _=HOME_ROOT.set(root);
        "requested; waiting for GameUI"
    }
    pub(super) fn ready(app:&App){
        static ONCE:OnceLock<&'static str>=OnceLock::new();
        ONCE.get_or_init(||{
            let result=start(app);
            if result!="requested; waiting for GameUI"{
                HOME_STATUS.store(match result {
                    "shared or disabled host; skipped"=>3,
                    "incomplete or unexpected private files; skipped"=>4,
                    "host policy; skipped"=>5,
                    "startup declined"=>6,
                    _=>7
                },Release);
                STARTUP_UNTIL.store(0,Release);
            } else {
                let _=HOME_STATUS.compare_exchange(1,8,std::sync::atomic::Ordering::AcqRel,Acquire);
            }
            trace(&format!("portable home: {result}"));
            result
        });
    }
}

#[unsafe(no_mangle)]
pub extern "system" fn iFruitDeckV2() -> *const Api {
    TRACE.store(std::env::var_os("PD_TRACE").is_some(), Relaxed);
    let Some(dir) = browser_dir() else {
        return std::ptr::null();
    };
    let path = dir.join("Browser.dll");
    let Ok(art) = std::fs::read(dir.join("atlas.rgba")) else {
        return std::ptr::null();
    };
    if art.len() != ICON * 2 + CAPTION + CARD * 2 || !path.is_file() {
        return std::ptr::null();
    }
    if APP.set(App { path, art }).is_err(){return &API}
    if dir.parent().is_some_and(|p|p.join("Home/PortableHome.enabled").is_file()){
        NATIVE_ONLY.store(true,Release);
        STARTUP_UNTIL.store(ms()+7000,Release);
    }
    // Build the catalogue away from the render thread, from declarative profiles.
    let _ = std::thread::Builder::new()
        .name("iFruitDeck catalogue".into())
        .spawn(|| {
            if let Some(app) = APP.get() {
                #[cfg(windows)]
                portable_home::select(app);
                let status = RUNNER.get_or_init(|| load_viewer(app)).map_or(-1, |f| f(0));
                trace(&format!("catalogue startup {status}"));
                #[cfg(windows)]
                if status==0 { portable_home::ready(app); } else {HOME_STATUS.store(2,Release);STARTUP_UNTIL.store(0,Release);}
            }
        });
    trace("registered Browser");
    &API
}
// Stable geometry of the circular 4-column phone home grid on Series X 1.0.2.1.
const CX: [usize; 4] = [100, 204, 308, 412];
fn pos(id: usize) -> (usize, usize) {
    (CX[id % 4], 374 + 117 * (id / 4))
}
fn offset(x: usize, y: usize) -> usize {
    ((y - TOP) * W + x) * 4
}
fn pixel(b: &[u8], x: usize, y: usize) -> [i32; 3] {
    let i = offset(x, y);
    [b[i] as i32, b[i + 1] as i32, b[i + 2] as i32]
}
fn home(b: &[u8]) -> bool {
    if b.len() != CROP {
        return false;
    }
    let near = |x, y, c: [i32; 3], d| {
        pixel(b, x, y)
            .into_iter()
            .zip(c)
            .all(|(v, t)| (v - t).abs() <= d)
    };
    [
        near(224, 354, [25, 150, 75], 46),
        near(184, 393, [25, 150, 75], 46),
        near(308, 374, [180, 187, 190], 38),
        near(288, 510, [211, 6, 6], 55),
        near(328, 470, [211, 6, 6], 55),
        near(432, 470, [5, 166, 230], 55),
        near(204, 470, [255, 255, 255], 40),
        near(432, 490, [5, 185, 230], 55),
    ]
    .into_iter()
    .filter(|v| *v)
    .count()
        >= 6
}
fn focused(b:&[u8])->Option<usize>{ring(b,false)}
fn unique_ring(b:&[u8])->Option<usize>{ring(b,true)}
fn ring(b: &[u8], strict:bool) -> Option<usize> {
    // A bright wallpaper is not a selection. Require a narrow highlight
    // next to a darker inner edge on the phone's ellipse.
    let rim = |x: usize, y: usize, u: usize, v: usize| {
        let p = pixel(b, x, y);
        p.iter().all(|k| *k > 226)
            && p.iter().sum::<i32>() - pixel(b, u, v).iter().sum::<i32>() > 38
    };
    let mut best = None;
    let mut best_score = 6;
    for id in 0..16 {
        let (x, y) = pos(id);
        let mut score = 0;
        for d in [0, 5, 10] {
            for sign in [-1, 1] {
                if (40..=45).any(|r| {
                    rim(
                        (x as i32 + sign * r) as usize,
                        y + d,
                        (x as i32 + sign * 39) as usize,
                        y + d,
                    )
                }) {
                    score += 1
                }
                if (46..=50).any(|r| {
                    rim(
                        x + d,
                        (y as i32 + sign * r) as usize,
                        x + d,
                        (y as i32 + sign * 44) as usize,
                    )
                }) {
                    score += 1
                }
            }
        }
        if strict && score>6 && best.is_some(){return None}
        if score > best_score {
            best_score = score;
            best = Some(id)
        }
    }
    best
}
const ATLAS: usize = ICON * 2 + CAPTION + CARD * 2;
static TILES: Mutex<Vec<Arc<Vec<u8>>>> = Mutex::new(Vec::new());
static ACTIVE: AtomicU32 = AtomicU32::new(0);
static COUNT: AtomicU32 = AtomicU32::new(1);
static ROOM: AtomicU32 = AtomicU32::new(1);
fn last_slot(slot: usize) -> usize {
    let n = COUNT.load(Relaxed).min(ROOM.load(Relaxed)).clamp(1, 6) as usize;
    (slot + n - 1).min(15)
}
fn selected(slot: usize) -> usize {
    (slot + ACTIVE.load(Relaxed) as usize).min(last_slot(slot))
}
#[unsafe(no_mangle)]
pub extern "system" fn DeckIndex() -> i32 {
    ACTIVE.load(Relaxed) as i32
}
#[unsafe(no_mangle)]
pub extern "system" fn DeckCapacity() -> i32 {
    ROOM.load(Relaxed) as i32
}
#[unsafe(no_mangle)]
pub extern "system" fn DeckTiles(buf: *const u8, bytes: i32) -> i32 {
    if buf.is_null() || bytes <= 0 || bytes as usize % ATLAS != 0 || bytes as usize > ATLAS * 6 {
        return 0;
    }
    // Managed code lends a pinned buffer only for this call. Copy before returning.
    let raw = unsafe { std::slice::from_raw_parts(buf, bytes as usize) };
    let items: Vec<_> = raw
        .chunks_exact(ATLAS)
        .map(|p| Arc::new(p.to_vec()))
        .collect();
    let n = items.len() as u32;
    if let Ok(mut tiles) = TILES.lock() {
        *tiles = items;
        ACTIVE.fetch_min(n - 1, Relaxed);
        COUNT.store(n, Relaxed);
        trace(&format!("published tiles={n}"));
        return 1;
    }
    0
}
fn free_slot(b: &[u8]) -> usize {
    // Never paint over a later chapter's extra icon. A spare row is available.
    (10..16).find(|&id| empty_cell(b, id)).unwrap_or(16)
}
fn empty_cell(b: &[u8], id: usize) -> bool {
    let (x, y) = pos(id);
    let mut edges = 0;
    for j in (y - 27..y + 28).step_by(4) {
        for i in (x - 27..x + 28).step_by(4) {
            let a = pixel(b, i, j);
            let c = pixel(b, i + 3, j + 2);
            if (0..3).any(|n| (a[n] - c[n]).abs() > 44) {
                edges += 1
            }
        }
    }
    edges < 14
}
#[derive(Default)]
struct Grid {
    frame: u64,
    key: usize,
    focus: Option<usize>,
    slot: usize,
    pixels: Vec<u8>,
    idle: Vec<u8>,
    shown: Option<usize>,
    miss: u8,
}
static GRID_DATA: LazyLock<Mutex<Grid>> = LazyLock::new(|| Mutex::new(Grid::default()));
static FREEZE_UNTIL: AtomicU32 = AtomicU32::new(0);
static MODE: AtomicU32 = AtomicU32::new(0);
static SEEN: AtomicU64 = AtomicU64::new(0);
// There may be no presents at all while the host is minimized. Treat a
// delivery gap differently from receiving actual non-phone pixels.
static BACKGROUND: AtomicBool = AtomicBool::new(false);
static RELEASE: AtomicBool = AtomicBool::new(false);
static CURSOR: AtomicU64 = AtomicU64::new(0);
static FLAGS: AtomicU32 = AtomicU32::new(0);
static LAST_BACK: AtomicU64 = AtomicU64::new(0);
static BACK_PENDING: AtomicU64 = AtomicU64::new(0);
static PAD_GUARD: AtomicU64 = AtomicU64::new(0);
static LAST_TAP: AtomicU64 = AtomicU64::new(0);
// Keep both channels in one atomic snapshot. Each exceeds a byte at 260%.
static SPEED: AtomicU32 = AtomicU32::new(100 | (100 << 16));
fn mouse_target(normalized:f32, span:f32, extent:f32, scale:f32)->f32 {
    let linear=span*scale;
    // A slow centre must not make buttons at either edge inaccessible.
    let u=(normalized-0.5)*2.;
    (extent+u*linear+u*u*u*(extent-linear).max(0.))*0.5
}
#[unsafe(no_mangle)]
pub extern "system" fn DeckSpeed(mouse: u32, stick: u32) {
    SPEED.store(mouse.clamp(20,300) | (stick.clamp(20,300) << 16), Relaxed);
}
static OPENED: AtomicU64 = AtomicU64::new(0);
static DRAWN: AtomicBool = AtomicBool::new(false);
static GENERATION: AtomicU64 = AtomicU64::new(0);
static OUTPUT: Mutex<Option<Arc<Vec<u8>>>> = Mutex::new(None);

fn close_app(to: u32) { close_reason(to,"grid") }
// MODE becomes OFF before the previous render frame and queues are released.
// Serialize only session transitions, not normal polling or WebView activity.
// Never call mode(), the managed viewer, or join the worker under this lock.
static TRANSITION: Mutex<()> = Mutex::new(());
fn close_reason(to: u32, why: &'static str) {
    retire_session(to, why, None);
}
fn retire_session(to: u32, why: &'static str, expected: Option<u64>) {
    let _transition = TRANSITION.lock().unwrap_or_else(|e| e.into_inner());
    if let Some(session) = expected {
        // A delayed host callback must not tear down the next browser.
        if LzActive(session) == 0 { return; }
    }
    let to=if native_home(){ OFF }else{ to };
    let old = MODE.swap(to, Relaxed);
    if old == WEB {
        if TRACE.load(Relaxed) {
            let now=ms();
            trace(&format!("closure reason={why} age_ms={} seen_ms={}",
                now.saturating_sub(OPENED.load(Relaxed)),now.saturating_sub(SEEN.load(Relaxed))));
        }
        clear_game_back();
        GENERATION.fetch_add(1, Relaxed);

        if let Ok(mut out) = OUTPUT.lock() {
            out.take();
        }
        if let Ok(mut ch) = RX.lock() {
            ch.take();
        }
        FLAGS.store(0, Relaxed);
        trace("close");
    }
    if old >= PICK {
        RELEASE.store(true, Relaxed)
    }
    if to == OFF {
        FREEZE_UNTIL.store(0, Relaxed);
        trace("phone hidden")
    }
}
extern "system" fn mode() -> u32 {
    let v = MODE.load(Relaxed);
    let back=BACK_PENDING.load(Acquire);
    if v==WEB && back!=0 && ms().saturating_sub(back)>550 &&
        BACK_PENDING.compare_exchange(back,0,Release,Relaxed).is_ok() {
        close_reason(PICK,"back-timeout");
        return MODE.load(Relaxed);
    }
    if v != OFF && !BACKGROUND.load(Relaxed) && ms().saturating_sub(SEEN.load(Relaxed)) > 780 {
        close_reason(OFF,"watchdog");
        return OFF;
    }
    v
}
extern "system" fn observe(key: usize, frame: u64, src: *const u8, bytes: usize) {
    if bytes != CROP || src.is_null() {
        return;
    }
    // SAFETY: ABI v2 lends exactly bytes valid for the duration of this call.
    let b = unsafe { std::slice::from_raw_parts(src, bytes) };
    let valid = home(b);
    let Ok(mut grid) = GRID_DATA.try_lock() else {
        return;
    };
    if key == grid.key && frame <= grid.frame {
        return;
    }
    if !valid {
        if native_home() && key==grid.key {reset_landing();}
        if key == grid.key && MODE.load(Relaxed) > 0 {
            // The same submitted surface may be observed twice in one frame.
            // Count distinct missing frames only, just like successful samples.
            grid.frame = frame;
            grid.miss = grid.miss.saturating_add(1);
            if grid.miss >= 2 {
                close_reason(OFF,"surface");
            }
        }
        return;
    }
    if !native_home() && (NATIVE_ONLY.load(Acquire) || ms()<STARTUP_UNTIL.load(Acquire)) {
        grid.key=key;grid.frame=frame;grid.miss=0;
        SEEN.store(ms(),Relaxed);
        return;
    }
    if native_home() {
        // Track the real phone surface, never repaint its wallpaper, label or grid.
        observe_landing(key,b);
        grid.key=key;grid.frame=frame;grid.miss=0;
        SEEN.store(ms(),Relaxed);
        drop(grid);
        consume_native();
        return;
    }
    let before = mode();
    grid.key = key;
    grid.frame = frame;
    grid.miss = 0;
    if before != WEB {
        let focus = focused(b);
        if before == OFF || grid.focus != focus {
            if TRACE.load(Relaxed) {
                trace(&format!("grid focus={focus:?}"))
            }
        }
        grid.focus = focus;
        if before == OFF || grid.slot < 10 || grid.slot >= 16 {
            grid.idle.clear();
            grid.slot = free_slot(b);
            let room = (grid.slot..16).take_while(|&n| empty_cell(b, n)).count();
            ROOM.store(room as u32, Relaxed);
            ACTIVE.store(0, Relaxed);
            if TRACE.load(Relaxed) {
                trace(&format!("free slots={room}"));
            }
        }
        if grid.slot >= 16 {
            return;
        }
        let anchor = grid.slot - 1;
        if focus.is_some() && focus != Some(anchor) {
            remember_idle(b, anchor, &mut grid.idle);
        }
        let wait = FREEZE_UNTIL.load(Relaxed);
        if wait == 0 || focus == Some(wait as usize - 1) || before == OFF {
            grid.shown = focus;
            grid.pixels.resize(CROP, 0);
            grid.pixels.copy_from_slice(b);
        }
    }
    SEEN.store(ms(), Relaxed);
    if before == OFF {
        MODE.store(GRID, Relaxed);
        if TRACE.load(Relaxed) {
            trace(&format!("home slot={}", grid.slot))
        }
    }
}

fn send(msg: impl Into<String>) {
    let cmd=msg.into();
    let Ok(mut rx)=RX.lock() else{return};
    let Some((id,q))=rx.as_mut() else{return};
    if LzActive(*id)==0{return}
    // Keep press/move/release ordering without replaying a backlog of old positions.
    if cmd.starts_with("move ") && q.back().is_some_and(|s|s.starts_with("move ")) {
        q.pop_back();
    }
    if cmd=="uiBack" || cmd.starts_with("up ") {
        if q.len()>=128 { q.retain(|s| !s.starts_with("move ")); }
        if q.len()>=128 { q.pop_front(); }
    }
    if q.len()<128 {q.push_back(cmd);}
}
static RX: Mutex<Option<(u64,std::collections::VecDeque<String>)>> = Mutex::new(None);
static RUNNER: OnceLock<Option<extern "system" fn(u64) -> i32>> = OnceLock::new();
static READY: AtomicBool = AtomicBool::new(false);
static NUM: AtomicU32 = AtomicU32::new(0);
fn load_viewer(app: &App) -> Option<extern "system" fn(u64) -> i32> {
    use std::os::windows::ffi::OsStrExt;
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn LoadLibraryExW(name: *const u16, file: usize, flags: u32) -> usize;
        fn GetProcAddress(module: usize, name: *const u8) -> *const std::ffi::c_void;
    }
    let file = app.path.with_file_name("FrameSource.dll");
    let name: Vec<u16> = file.as_os_str().encode_wide().chain([0]).collect();
    // Load only the co-installed capture library in our own runtime.
    // DLL directory and System32 only. Retained until VODKA exits.
    unsafe {
        let module = LoadLibraryExW(name.as_ptr(), 0, 0x100 | 0x800);
        if module == 0 {
            return None;
        }
        let entry = GetProcAddress(module, c"RunDeck".as_ptr().cast());
        if entry.is_null() {
            return None;
        }
        Some(std::mem::transmute::<
            *const std::ffi::c_void,
            extern "system" fn(u64) -> i32,
        >(entry))
    }
}
#[unsafe(no_mangle)]
pub extern "system" fn LzActive(id: u64) -> i32 {
    (id != 0 && GENERATION.load(Relaxed) == id && MODE.load(Relaxed) == WEB) as i32
}
#[unsafe(no_mangle)]
pub extern "system" fn LzVisible(id:u64)->i32 {
    (LzActive(id)!=0 && !BACKGROUND.load(Relaxed) && web_route()!=2
        && ms().saturating_sub(SEEN.load(Relaxed))<600) as i32
}
#[unsafe(no_mangle)]
pub extern "system" fn LzBackHandled(id:u64){
    if LzActive(id)!=0 { BACK_PENDING.store(0,Release); }
}
#[unsafe(no_mangle)]
pub extern "system" fn LzRead(id: u64, buf: *mut u8, cap: i32) -> i32 {
    if buf.is_null() || cap != 128 || LzActive(id) == 0 {
        return -1;
    }
    let Ok(mut rx) = RX.lock() else {
        return -1;
    };
    let Some((epoch, ch)) = rx.as_mut() else {
        return -1;
    };
    if *epoch != id {
        return -1;
    }
    match ch.pop_front() {
        Some(cmd) if cmd.len() <= 128 => {
            // The managed caller lends the 128-byte command buffer for this call.
            unsafe { std::ptr::copy_nonoverlapping(cmd.as_ptr(), buf, cmd.len()) };
            cmd.len() as i32
        }
        None => 0,
        _ => -1,
    }
}
#[unsafe(no_mangle)]
pub extern "system" fn LzFrame(id: u64, flags: u8, buf: *const u8, len: i32) -> i32 {
    if buf.is_null() || len as usize != LEN || LzActive(id) == 0 {
        return 0;
    }
    let Some(mut out) = OUTPUT.lock().ok() else {
        return 0;
    };
    if LzActive(id) == 0 {
        return 0;
    }
    let mut frame = out
        .take()
        .and_then(|f| Arc::try_unwrap(f).ok())
        .unwrap_or_else(|| vec![0; LEN]);
    // The local STA owns pixels. Never keep its pointer after this call.
    let bytes = unsafe { std::slice::from_raw_parts(buf, LEN) };
    for (p, s) in frame.chunks_exact_mut(4).zip(bytes.chunks_exact(4)) {
        p.copy_from_slice(&[s[2], s[1], s[0], 255]);
    }
    *out = Some(Arc::new(frame));
    if (FLAGS.swap(flags as u32,Relaxed)^flags as u32)&32!=0 {
        PAD_GUARD.store(ms()+180,Release);
    }
    let n = NUM.fetch_add(1, Relaxed) + 1;
    if flags & 8 != 0 && !READY.swap(true, Relaxed) {
        trace("navigation complete");
    }
    if TRACE.load(Relaxed) && (n == 1 || n == 30 || n % 240 == 0) {
        trace(&format!(
            "web frame={n} direct={} ready={}",
            flags & 4 != 0,
            flags & 8 != 0
        ));
    }
    1
}
fn open() {
    let Some(app) = APP.get() else {
        return;
    };
    let transition = TRANSITION.lock().unwrap_or_else(|e| e.into_inner());
    let current = MODE.load(Acquire);
    if if native_home(){current!=OFF}else{!matches!(current, GRID | PICK)} {
        return;
    }
    let session = GENERATION.fetch_add(1, Relaxed) + 1;
    PAD_GUARD.store(0,Release);
    LAST_TAP.store(0,Relaxed);
    *RX.lock().unwrap_or_else(|e| e.into_inner())=Some((session,std::collections::VecDeque::with_capacity(128)));
    OPENED.store(ms(), Relaxed);
    LAST_BACK.store(0,Relaxed);
    BACK_PENDING.store(0,Release);
    FLAGS.store(0, Relaxed);
    DRAWN.store(false, Relaxed);
    READY.store(false, Relaxed);
    NUM.store(0, Relaxed);
    MODE.store(WEB, Release);
    drop(transition);
    trace(&format!("open tile={}", DeckIndex()));
    let started = std::thread::Builder::new()
        .name("Browser host".into())
        .spawn(move || {
            if LzActive(session) == 0 {
                return;
            }
            if TRACE.load(Relaxed) {
                trace(&format!(
                    "embedded DLL session={session} pid={}",
                    std::process::id()
                ));
            }
            let result = RUNNER
                .get_or_init(|| load_viewer(app))
                .map_or(-1, |f| f(session));
            if TRACE.load(Relaxed) {
                trace(&format!("embedded DLL returned {result}"));
            }
            retire_session(PICK,"host-return",Some(session));
        });
    if started.is_err() {
        retire_session(PICK,"host-start",Some(session));
    }
}
fn overlay(dest: &mut [u8], art: &[u8], w: usize, h: usize, x: usize, y: usize) {
    for j in 0..h {
        let d = &mut dest[(y + j) * 2048 + x * 4..][..w * 4];
        let s = &art[j * w * 4..][..w * 4];
        for (dp, sp) in d.chunks_exact_mut(4).zip(s.chunks_exact(4)) {
            match sp[3] {
                0 => {}
                255 => dp.copy_from_slice(sp),
                a => {
                    let a = a as u32;
                    for c in 0..3 {
                        dp[c] = ((sp[c] as u32 * a + dp[c] as u32 * (255 - a) + 127) / 255) as u8
                    }
                    dp[3] = 255;
                }
            }
        }
    }
}
fn unselect(b: &mut [u8], id: usize) {
    let (x, y) = pos(id);
    for j in y - 52..=y + 52 {
        for i in x - 48..=x + 48 {
            let dx = i as f32 - x as f32;
            let dy = j as f32 - y as f32;
            let r = dx * dx + dy * dy * 0.79;
            if r >= 1590. && r <= 2050. {
                let from = offset(
                    (x as f32 + dx * 1.14) as usize,
                    (y as f32 + dy * 1.14) as usize,
                );
                let at = offset(i, j);
                b.copy_within(from..from + 4, at);
            }
        }
    }
}
// Retain the game's live caption, border, transparency and wallpaper.
// Only the bright letter strokes inside the existing pill may be repainted.
// No replacement panel or resampling across the bottom of the phone.
fn clear_text(b: &mut [u8], base: usize) {
    const L: usize = 182;
    const R: usize = 330;
    const Y: usize = 868;
    const N: usize = 36;
    // The title composites a dark translucent backing with light neutral glyphs.
    // Interpolate only inside short letter strokes, from their immediate neighbours.
    for y in Y..Y + N {
        let row = offset(0, y) - base;
        let mut mask = [false; W];
        for x in L..R {
            let at = row + x * 4;
            let col = &b[at..at + 3];
            if *col.iter().min().unwrap() > 84
                && col.iter().max().unwrap() - col.iter().min().unwrap() < 45
            {
                mask[x - 1..=x + 1].fill(true);
            }
        }
        let mut x = L - 1;
        while x <= R {
            if !mask[x] {
                x += 1;
                continue;
            }
            let a = x - 1;
            while x <= R && mask[x] {
                x += 1;
            }
            let d = x - a;
            for k in a + 1..x {
                for c in 0..3 {
                    let p = b[row + a * 4 + c] as usize;
                    let q = b[row + x * 4 + c] as usize;
                    b[row + k * 4 + c] = ((p * (x - k) + q * (k - a) + d / 2) / d) as u8;
                }
            }
        }
    }
}
fn caption(b: &mut [u8], atlas: &[u8]) {
    clear_text(b, 0);
    overlay(b, atlas, 256, 76, 128, 848 - TOP);
}
const TILE: usize = 104;
// Only retain a neutral tile from this opening of the phone. A different
// wallpaper, save, or session must not reuse a previous ring background.
fn remember_idle(b: &[u8], id: usize, tile: &mut Vec<u8>) {
    let (x, y) = pos(id);
    tile.resize(ICON, 0);
    for j in 0..TILE {
        let at = offset(x - 52, y - 52 + j);
        tile[j * 416..][..416].copy_from_slice(&b[at..at + 416]);
    }
}
fn move_focus(b: &mut [u8], slot: usize, id: usize, idle: &[u8], art: &[u8]) {
    let (x, y) = pos(slot);
    let (px, py) = pos(id);
    if idle.len() != ICON {
        // Rare first view already anchored on Settings, without an idle tile.
        unselect(b, id);
        overlay(b, &art[ICON..], 104, 104, x - 52, y - 52 - TOP);
        return;
    }
    // Restore the old highlight using this opening's idle frame. Do not
    // transfer pixels from the Settings icon or its wallpaper.
    for j in 0..TILE {
        for i in 0..TILE {
            let dx=i as f32-51.5;
            let dy=j as f32-51.5;
            let r=dx*dx+dy*dy*0.79;
            if !(1460.0..=2180.0).contains(&r){continue}
            let src=offset(px+i-52,py+j-52);
            let at=(j*TILE+i)*4;
            b[src..src+4].copy_from_slice(&idle[at..at+4]);
        }
    }
    overlay(b,&art[ICON..],104,104,x-52,y-52-TOP);
}
fn pointer_visible(m: u32, packed: u64, now: u64) -> bool {
    m == WEB && packed != 0 && now.saturating_sub(packed >> 32) < 1150
}
fn shortcut(k: usize) -> Option<&'static str> {
    match k {
        0x41 => Some("selectAll"),
        0x43 => Some("copy"),
        0x56 => Some("paste"),
        0x58 => Some("cut"),
        0x5a => Some("undo"),
        0x59 => Some("redo"),
        _ => None,
    }
}
fn cursor(b: &mut [u8], x: usize, y: usize) {
    let height = b.len() / 2048;
    for j in y.saturating_sub(11)..(y + 12).min(height) {
        for i in x.saturating_sub(11)..(x + 12).min(512) {
            let r = i.abs_diff(x).pow(2) + j.abs_diff(y).pow(2);
            let c = match r {
                0..=14 => [243, 246, 249, 255],
                15..=28 => [18, 19, 24, 255],
                29..=41 => [245, 250, 255, 255],
                42..=54 => [5, 19, 21, 255],
                _ => continue,
            };
            let off = (j * 512 + i) * 4;
            b[off..off + 4].copy_from_slice(&c);
        }
    }
}
thread_local! {static COMPOSE:RefCell<Vec<u8>>=RefCell::new(Vec::new());}
extern "system" fn paint(key: usize, _frame: u64, dst: *mut u8, len: usize) -> u32 {
    let Some(app) = APP.get() else { return 0 };
    let m = mode();
    if dst.is_null() || m == OFF || len != if m == WEB { LEN } else { CROP } {
        return 0;
    }
    COMPOSE.with_borrow_mut(|pix| {
        pix.resize(len, 0);
        let cur = CURSOR.load(Relaxed);
        let (mx, my) = ((cur & 65535) as usize, ((cur >> 16) & 65535) as usize);
        let pointer = pointer_visible(m, cur, ms());
        let Ok(mut grid) = GRID_DATA.lock() else {
            return 0;
        };
        if native_home() && m!=WEB {return 0}
        if key != grid.key || (!native_home() && (grid.pixels.len()!=CROP || grid.slot>=16)) {
            return 0;
        }
        if m == WEB {
            drop(grid);
            let present = OUTPUT.lock().ok().and_then(|v| v.clone());
            if let Some(frame) = present {
                pix.copy_from_slice(&frame);
                if !DRAWN.swap(true, Relaxed) {
                    trace("composed 512x1024");
                }
            } else {
                for p in pix.chunks_exact_mut(4) {
                    p.copy_from_slice(&[14, 24, 24, 255]);
                }
                let delay = ms().saturating_sub(OPENED.load(Relaxed));
                let at = ICON * 2 + CAPTION + if delay > 7000 { CARD } else { 0 };
                let tile = TILES
                    .lock()
                    .ok()
                    .and_then(|v| v.get(DeckIndex() as usize).cloned());
                let art = tile.as_ref().map(|t| t.as_slice()).unwrap_or(&app.art);
                overlay(pix, &art[at..], 384, 192, 64, 393);
                let x = (delay / 4 % 235) as usize;
                for j in 615..620 {
                    for i in 117 + x..161 + x {
                        let p = (j * W + i) * 4;
                        pix[p..p + 4].copy_from_slice(&[57, 233, 165, 255]);
                    }
                }
            }
            if pointer {
                cursor(pix, mx, my)
            }
        } else {
            pix.copy_from_slice(&grid.pixels);
            let slot = grid.slot;
            let picked = m == PICK && grid.shown == Some(slot - 1);
            let Ok(tiles) = TILES.lock() else { return 0 };
            let current = selected(slot);
            let art = tiles
                .get(current - slot)
                .map(|v| v.as_slice())
                .unwrap_or(&app.art);
            for n in slot..=last_slot(slot) {
                if picked && n == current {
                    continue;
                }
                let (x, y) = pos(n);
                let image = tiles
                    .get(n - slot)
                    .map(|v| v.as_slice())
                    .unwrap_or(&app.art);
                overlay(pix, image, 104, 104, x - 52, y - 52 - TOP);
            }
            if picked {
                move_focus(pix, current, slot - 1, &grid.idle, art);
                caption(pix, &art[2 * ICON..]);
            }
            // The game changes focus on a single frame. Do not retain, blend or
            // re-paint the previous label over the next wallpaper or selection.
            drop(grid);
        }
        // SAFETY: ABI v2 guarantees len writable bytes for the duration of this call.
        unsafe { std::ptr::copy_nonoverlapping(pix.as_ptr(), dst, len) };
        1
    })
}
#[derive(Default)]
struct Input {
    old: u32,
    old_keys: u32,
    stick: u32,
    pending: u32,
    x: f32,
    y: f32,
    move_at: u64,
    scroll_at: u64,
    repeat_key_at: u64,
    tick: u64,
    pressed: bool,
    pad_click: bool,
    hover: bool,
    last_mouse: Option<(i32, i32)>,
    selected_by_mouse: bool,
    target: Option<usize>,
    sent_from: Option<usize>,
    expires: u64,
    pulse_until: u64,
    hide_until: u64,
    pulse: u32,
    forward: u32,
    deferred: u32,
}
impl Input {
    fn new() -> Self {
        Self {
            x: 256.,
            y: 468.,
            ..Self::default()
        }
    }
    fn point(&mut self, dx: f32, dy: f32) {
        let before = (self.x as u32, self.y as u32);
        self.x = (self.x + dx).clamp(0., 511.);
        self.y = (self.y + dy).clamp(0., 1023.);
        if before == (self.x as u32, self.y as u32) {
            return;
        }
        if mode() == WEB {
            CURSOR.store(
                (ms() << 32) | ((self.y as u64) << 16) | (self.x as u64),
                Relaxed,
            );
        }
        if mode() == WEB {
            if self.pressed || ms() >= self.move_at {
                self.event("move");
                self.move_at = ms() + 17
            }
        } else {
            let slot = GRID_DATA.lock().map(|g| g.slot).unwrap_or(16);
            let hit = (slot..=last_slot(slot)).find(|id| {
                let z = pos(*id);
                (self.x - z.0 as f32).abs() < 45. && (self.y - z.1 as f32).abs() < 49.
            });
            self.hover = hit.is_some();
            if let Some(id) = hit {
                if mode() == PICK {
                    ACTIVE.store((id - slot) as u32, Relaxed);
                    self.selected_by_mouse = true;
                } else if self.target.is_none() && self.hide_until == 0 {
                    self.begin_route(id, slot, ms());
                    self.hover = true;
                    self.selected_by_mouse = true;
                }
            } else if self.selected_by_mouse && mode() == PICK {
                self.selected_by_mouse = false;
                MODE.store(GRID, Relaxed);
            }
        }
    }
    fn event(&self, name: &str) {
        send(format!("{name} {} {}", self.x as u32, self.y as u32));
    }
    fn click(&mut self, down: bool) {
        if self.pressed == down {
            return;
        }
        if !down && mode()==WEB { self.event("move"); }
        LAST_TAP.store(ms(),Relaxed);
        self.pressed = down;
        self.event(if down { "down" } else { "up" });
        if down {
            trace("activate pointer");
        }
    }
    fn wheel(&self, delta: i32) {
        send(format!(
            "wheel {} {} {}",
            self.x as u32,
            (self.y as u32).max(85),
            delta.clamp(-1200, 1200)
        ));
        trace("scroll");
    }
    fn select(&mut self) {
        MODE.store(PICK, Relaxed);
        self.selected_by_mouse = false;
        trace(&format!("selected tile={}", DeckIndex()));
    }
    fn launch(&mut self) {
        self.pressed = false;
        self.pad_click = false;
        self.selected_by_mouse = false;
        self.hover = false;
        self.x = 256.;
        self.y = 445.;
        self.last_mouse = None;
        CURSOR.store(0, Relaxed);
        open()
    }
    fn back(&mut self) {
        trace("navigation back");
        // Decide on the UI thread after preceding taps, not via a possibly
        // stale frame. Coalesce physical SDL and delayed semantic Back edges.
        let now=ms();
        let last=LAST_BACK.load(Relaxed);
        if last!=0 && now.saturating_sub(last)<185 {return}
        if BACK_PENDING.load(Acquire)!=0 {return}
        let view=FLAGS.load(Relaxed);
        if view&32==0 && now<PAD_GUARD.load(Acquire){return}
        LAST_BACK.store(now,Relaxed);
        if self.pressed { self.click(false); }
        self.pad_click=false;
        CURSOR.store(0,Relaxed);
        // Page-level exits do not wait for a hung renderer or command queue.
        // Leave panel and editor cancellation to their actual UI owner.
        if NUM.load(Relaxed)==0 || (view&17==0 && now.saturating_sub(LAST_TAP.load(Relaxed))>200) {
            close_reason(PICK,"back");
        }else{
            BACK_PENDING.store(now,Release);
            send("uiBack");
        }
    }
    fn begin_route(&mut self, to: usize, _slot: usize, now: u64) {
        self.target = Some(to);
        self.expires = now + 1800;
        self.sent_from = None;
        self.deferred = 0;
        self.pulse_until = 0;
        self.pulse = 0;
        self.forward = 0;
        self.hover = false;
        self.selected_by_mouse = false;
        CURSOR.store(0, Relaxed);
        // Avoid a one-frame flash of the intermediate native anchor.
        FREEZE_UNTIL.store(to as u32 + 1, Relaxed);
        trace(&format!("route to {to}"));
    }
    fn clear_route(&mut self) {
        self.target = None;
        self.sent_from = None;
        self.pulse_until = 0;
        self.pulse = 0;
        self.deferred = 0;
        self.forward = 0;
        FREEZE_UNTIL.store(0, Relaxed);
    }
    fn dismiss_phone(&mut self, now: u64) {
        self.clear_route();
        self.selected_by_mouse = false;
        self.hover = false;
        self.last_mouse = None;
        CURSOR.store(0, Relaxed);
        // Keep the visual focus until the native hide animation starts.
        // Emit one ordinary B press, including for taps between game polls.
        self.pulse = B;
        self.pulse_until = now + 145;
        self.forward = B;
        self.hide_until = now + 620;
        trace("dismiss phone: single B");
    }
    fn route(&mut self, now: u64, nav: u32) -> bool {
        let Some(target) = self.target else {
            return false;
        };
        let Some((focus, slot)) = GRID_DATA.lock().ok().map(|g| (g.focus, g.slot)) else {
            return true;
        };
        if now >= self.expires || slot >= 16 || slot < 10 {
            self.clear_route();
            if mode() == PICK {
                close_app(GRID);
            }
            trace("route expired: return control");
            return true;
        }
        let enter = target >= slot;
        let goal = target.min(slot - 1);
        if nav != 0 {
            self.deferred = nav;
        }
        if now < self.pulse_until {
            self.forward = self.pulse;
            return true;
        }
        let Some(id) = focus else {
            return true;
        };
        if id == goal {
            let again = self.deferred;
            self.clear_route();
            if enter {
                let mouse = self.selected_by_mouse;
                ACTIVE.store((target - slot) as u32, Relaxed);
                self.select();
                self.selected_by_mouse = mouse;
                if again & A != 0 {
                    self.launch();
                } else if again != 0 {
                    self.pending = again;
                }
            } else {
                close_app(GRID);
                trace(&format!("native grid: {goal}"));
                if again != 0 {
                    self.pending = again;
                }
            }
            return true;
        }
        // Never repeat a pulse blindly: wait for a fresh native cursor.
        if self.sent_from == Some(id) || (self.pulse_until != 0 && now < self.pulse_until + 55) {
            return true;
        }
        let key = native_step(id, goal, slot);
        self.sent_from = Some(id);
        self.pulse = key;
        self.pulse_until = now + 108;
        self.forward = key;
        trace(&format!("native step {id} -> {goal} key={key}"));
        true
    }
    fn sample(
        &mut self,
        pad: u32,
        keys: u32,
        x: f32,
        y: f32,
        rx: f32,
        ry: f32,
        focused_game: bool,
    ) -> bool {
        let now = ms();
        self.forward = 0;
        let delta = now.saturating_sub(self.tick).min(36) as f32;
        self.tick = now;
        let m = mode();
        if m == OFF {
            self.clear_route();
            self.hide_until = 0;
            self.pending = 0;
            self.old = pad;
            self.old_keys = keys;
            self.stick = 0;
            self.pressed = false;
            self.hover = false;
            self.last_mouse = None;
            self.selected_by_mouse = false;
            CURSOR.store(0, Relaxed);
            if RELEASE.load(Relaxed) && (pad | keys) & (A | B | UP | DOWN | LEFT | RIGHT) != 0 {
                return true;
            }
            RELEASE.store(false, Relaxed);
            return false;
        }
        if !focused_game {
            self.clear_route();
            self.hide_until = 0;
            self.pending = 0;
            CURSOR.store(0, Relaxed);
            if self.pressed {
                self.click(false);
            }
            self.old = pad;
            self.old_keys = keys;
            self.last_mouse = None;
            return m >= PICK;
        }
        let edge = pad & !self.old;
        let key_edge = keys & !self.old_keys;
        self.old = pad;
        self.old_keys = keys;
        let stick = if x.abs().max(y.abs()) < 0.6 {
            0
        } else if x.abs() > y.abs() {
            if x < 0. { LEFT } else { RIGHT }
        } else if y < 0. {
            DOWN
        } else {
            UP
        };
        let nav = edge | key_edge | (stick & !self.stick) | self.pending;
        if nav != 0 && TRACE.load(Relaxed) {
            trace(&format!("nav={nav} mode={m} pad={pad} keys={keys}"));
        }
        self.pending = 0;
        self.stick = stick;
        if self.hide_until != 0 {
            if now < self.hide_until {
                if now < self.pulse_until {
                    self.forward = B;
                }
                return true;
            }
            self.hide_until = 0;
        }
        if nav & B != 0 && (m == PICK || self.target.is_some()) && !RELEASE.load(Relaxed) {
            self.dismiss_phone(now);
            return true;
        }
        if self.target.is_some() {
            return self.route(now, nav);
        }
        if RELEASE.load(Relaxed) {
            if nav == 0
                && ((pad | keys) & (A | B | UP | DOWN | LEFT | RIGHT | 1) != 0 || stick != 0)
            {
                return true;
            }
            RELEASE.store(false, Relaxed);
        }
        if m == GRID {
            if nav == 0 {
                return false;
            }
            let Some((id, slot)) = GRID_DATA
                .lock()
                .ok()
                .and_then(|g| g.focus.map(|v| (v, g.slot)))
            else {
                return false;
            };
            if reaches(id, slot, nav) {
                let dest = if id == 0 && nav & LEFT != 0 {
                    slot
                } else {
                    neighbor(id, last_slot(slot), nav)
                };
                self.begin_route(dest, slot, now);
                return self.route(now, 0);
            }
            return false;
        }
        if m == PICK {
            if nav & A != 0 {
                self.launch();
            } else if nav & 1 != 0 {
                self.dismiss_phone(now);
            } else if nav & (UP | DOWN | LEFT | RIGHT) != 0 {
                self.selected_by_mouse = false;
                self.hover = false;
                let slot = GRID_DATA.lock().map(|g| g.slot).unwrap_or(10);
                let here = selected(slot);
                let next = neighbor(here, last_slot(slot), nav);
                if next != here && next >= slot {
                    ACTIVE.store((next - slot) as u32, Relaxed);
                    trace(&format!("selected tile={}", DeckIndex()));
                } else if next != here {
                    self.begin_route(next, slot, now);
                    return self.route(now, 0);
                } else {
                    trace(if nav & DOWN != 0 {
                        "edge down: stay"
                    } else {
                        "edge right: stay"
                    });
                }
            }
            return true;
        }
        // Keyboard characters come exclusively from the foreground window, not this poll.
        // Consume pad readings while the game phone has the web view.
        if self.pad_click && pad&A==0 {self.click(false);self.pad_click=false;}
        if edge & B != 0 {
            self.back();
            return true;
        }
        if FLAGS.load(Relaxed) & 32 != 0 {
            if edge & 4096 != 0 {self.event("padContext");return true;}
            if edge & (LB|RB)!=0 {
                match pad & (LB|RB) {
                    RB=>send("padSpace"), LB=>send("padLanguage"), _=>{}
                }
                return true;
            }
            let held = pad & (LEFT | RIGHT | UP | DOWN);
            let mut edge = edge & (LEFT | RIGHT | UP | DOWN | A | X | Y);
            if edge != 0 {
                self.repeat_key_at = now + 380;
            } else if held != 0 && now >= self.repeat_key_at {
                edge = held;
                self.repeat_key_at = now + 98;
            }
            if edge == 0 { return true; }
            send(if edge & A != 0 {
                "accept"
            } else if edge & X != 0 {
                "padErase"
            } else if edge & Y != 0 {
                "padDone"
            } else if edge & LEFT != 0 {
                "keyL"
            } else if edge & RIGHT != 0 {
                "keyR"
            } else if edge & UP != 0 {
                "keyU"
            } else {
                "keyD"
            });
            return true;
        }
        // The keyboard owns the pad above. Do not page-turn while dragging,
        // or dispatch a second navigation for a simultaneous D-pad edge.
        if edge & 4096 != 0 && !self.pressed {self.event("padContext");return true;}
        if edge & (LB|RB) != 0 && !self.pressed && pad & (A|X|Y|UP|DOWN|LEFT|RIGHT)==0 {
            match pad & (LB|RB) {
                LB => send("tabPrev"),
                RB => send("tabNext"),
                _ => {}
            }
            return true;
        }
        if edge & Y != 0 {
            send("tools")
        }
        if edge & X != 0 {
            send("padAddress")
        }
        let dead = |v: f32| {
            if v.abs() < 0.20 {
                0.
            } else {
                v.signum() * ((v.abs() - 0.20) / 0.80).powf(1.45)
            }
        };
        let speed=(SPEED.load(Relaxed)>>16) as f32 * 0.01;
        let (dx, dy) = (dead(x)*speed, -dead(y)*speed);
        if dx != 0. || dy != 0. {
            self.point(dx * delta * 1.01, dy * delta * 1.08)
        }
        if edge & A != 0 && !self.pressed {
            send("pad");
            self.click(true);
            self.pad_click = true;

        }
        let direction = if pad & UP != 0 {
            -1
        } else if pad & DOWN != 0 {
            1
        } else {
            0
        };
        let step=edge & (UP|DOWN)!=0;
        if step || now >= self.scroll_at {
            if direction != 0 {
                let cmd=if step {"padWheel"}else{"padRepeat"};
                send(format!("{cmd} {} {} {}",self.x as u32,(self.y as u32).max(85),190*direction));
                self.scroll_at = now + 165
            } else if ry.abs() > 0.22 {
                self.wheel((-125. * dead(ry)) as i32);
                self.scroll_at = now + 45
            }
        }
        if edge & LEFT != 0 {
            send("back")
        }
        if edge & RIGHT != 0 {
            send("forward")
        }
        if rx.abs() > 0.65 && ry.abs() < 0.20 && now >= self.scroll_at {
            self.point(rx * delta * 0.52, 0.);
        }
        true
    }
}
// Horizontal traversal is linear, vertical traversal clamps the last row.
// The existing first-icon LEFT shortcut is retained for RC2 users.
fn neighbor(id: usize, last: usize, edge: u32) -> usize {
    if edge & LEFT != 0 {
        return id.saturating_sub(1);
    }
    if edge & RIGHT != 0 {
        return (id + 1).min(last);
    }
    if edge & UP != 0 {
        return if id >= 4 { id - 4 } else { id };
    }
    if edge & DOWN != 0 && id / 4 < last / 4 {
        return (id + 4).min(last);
    }
    id
}
fn native_step(id: usize, to: usize, slot: usize) -> u32 {
    if id / 4 < to / 4 && id / 4 < (slot - 1) / 4 {
        DOWN
    } else if id / 4 > to / 4 {
        UP
    } else if id < to {
        RIGHT
    } else {
        LEFT
    }
}
fn reaches(id: usize, slot: usize, edge: u32) -> bool {
    id < slot && ((id == 0 && edge & LEFT != 0) || neighbor(id, last_slot(slot), edge) >= slot)
}
static INPUT: LazyLock<Mutex<Input>> = LazyLock::new(|| Mutex::new(Input::new()));
#[repr(C)]
#[derive(Default)]
struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}
#[link(name = "user32")]
unsafe extern "system" {
    fn GetForegroundWindow() -> usize;
    fn FindWindowExW(parent:usize, after:usize, class:*const u16, title:*const u16)->usize;
    fn IsWindowVisible(h:usize)->i32;
    fn GetClassNameW(h:usize, name:*mut u16, length:i32)->i32;
    fn GetWindowThreadProcessId(hwnd: usize, pid: *mut u32) -> u32;
    fn GetClientRect(hwnd: usize, r: *mut Rect) -> i32;
    fn SetCursor(h: usize) -> usize;
    fn GetKeyState(key: i32) -> i16;
}
// WorldSmith v2026.12.11 uses a non-activating top-level window for
// both its panel and its transient HUD. Look only at the class and geometry
// of our process's own window. Never toggle on F8 or inspect keyboard data.
// Returns 0: absent, 1: hidden, 2: HUD only, 3: navigation panel.
fn worldsmith_panel()->u32 {
    use std::sync::atomic::AtomicUsize;
    static WINDOW:AtomicUsize=AtomicUsize::new(0);
    static NEXT:AtomicU64=AtomicU64::new(0);
    static CLASS:LazyLock<Vec<u16>>=LazyLock::new(||"worldsmith_menu\0".encode_utf16().collect());
    let mut h=WINDOW.load(Relaxed);
    let ours=|h:usize|{
        let mut pid=0;
        let mut name=[0u16;32];
        unsafe{GetWindowThreadProcessId(h,&mut pid)!=0 && pid==std::process::id()
            && GetClassNameW(h,name.as_mut_ptr(),32)==(CLASS.len()-1) as i32
            && name[..CLASS.len()]==CLASS[..]}
    };
    if h==0 || !ours(h) {
        let now=ms();
        if now<NEXT.load(Relaxed){return 0}
        NEXT.store(now+750,Relaxed);
        h=0;
        for _ in 0..8 {
            h=unsafe{FindWindowExW(0,h,CLASS.as_ptr(),std::ptr::null())};
            if h==0 || ours(h){break}
        }
        if h==0 || !ours(h){WINDOW.store(0,Relaxed);return 0}
        WINDOW.store(h,Relaxed);
    }
    let mut r=Rect::default();
    if unsafe{IsWindowVisible(h)==0 || GetClientRect(h,&mut r)==0}{return 1}
    let (w,h)=(r.right,r.bottom);
    // Menu width 440 logical px; even a one-row menu has header, bar,
    // footer and toast space. Banners are only 52 high. Gauge = 230 square.
    if w<=0 || h*2<w {return 2}
    let mut client=Rect::default();
    if unsafe{GetClientRect(GetForegroundWindow(),&mut client)}!=0 {
        let k=(client.bottom as f32/1080.0).clamp(0.7,2.5);
        let gauge=(230.0*k).round() as i32;
        if (w-gauge).abs()<=3 && (h-gauge).abs()<=3 {return 2}
        // A combined gauge + status line uses the wider prompt's width.
        if (h-gauge-(52.0*k).round() as i32).abs()<=3 && w>gauge {return 2}
    }
    3
}
fn focus() -> bool {
    let mut pid = 0;
    unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut pid) };
    pid == std::process::id()
}
extern "system" fn poll(pad: u32, keys: u32, x: f32, y: f32, rx: f32, ry: f32) -> u32 {
    if host_menu() || (MODE.load(Relaxed) == OFF && !RELEASE.load(Relaxed)) {
        return 0;
    }
    let Ok(mut input) = INPUT.lock() else {
        return 0;
    };
    let used = input.sample(pad, keys, x, y, rx, ry, focus());
    if input.forward != 0 {
        input.forward
    } else {
        used as u32
    }
}

extern "system" fn message(hwnd: usize, msg: u32, key: usize, p: isize) -> u32 {
    // Handle transitions before consulting the watchdog; the first callback
    // after a suspended frame is often a focus message, not a texture sample.
    if msg == 7 {
        if BACKGROUND.swap(false, Relaxed) {
            SEEN.store(ms(), Relaxed);
        }
        return 0;
    }
    if msg == 8 {
        LOCAL_EXIT.store(0,Release);
        PAD_SEEN.store(0,Release);
        NATIVE_WANT.store(0,Release);
        BACKGROUND.store(true, Relaxed);
        clear_game_back();
        reset_landing();
    }
    // Internal render-thread samples. Unlike the UI session, this short
    // lease must survive retire_session and cover the first home frame.
    if msg==0x801b {
        return (native_home()&&!host_menu()&&!BACKGROUND.load(Relaxed)
            && MODE.load(Relaxed)==OFF&&ms().saturating_sub(SEEN.load(Relaxed))<180) as u32
    }
    if msg==0x801a {
        let panel=worldsmith_panel();
        if key!=0 || panel==3 {RENDER_MENU.store(ms()+75,Release);}
        // Bit zero alone controls yielding. Other bits are transition-only
        // diagnostics for ReShade, including the independent script result.
        let status=(panel<<1)|(MASK_STATUS.load(Acquire)<<3);
        if !host_menu(){return status}
        // Release an interrupted drag once, including pad-A. Never turn
        // menu navigation into a new click or a delayed phone action.
        if MODE.load(Relaxed)==WEB {
            if let Ok(mut a)=INPUT.try_lock(){
                if a.pressed {a.click(false);}
                a.pad_click=false;a.pending=0;a.old=0;a.old_keys=0;
                a.last_mouse=None;a.clear_route();
            }
        }
        return status|1
    }
    if host_menu() && msg!=8 {return if msg==0x8018 {2}else{0}}
    if msg==0x8019 && native_home() && !BACKGROUND.load(Relaxed){
        match key{
            1 if MODE.load(Relaxed)==WEB=>LOCAL_EXIT.store(((ms()+1800)<<1)|1,Release),
            2 if LOCAL_EXIT.load(Acquire)!=0=>LOCAL_EXIT.store((ms()+42)<<1,Release),
            3 if MODE.load(Relaxed)==WEB=>PAD_SEEN.store(ms(),Release),
            _=>{}
        }
        return 1
    }
    let m = mode();
    if msg==0x8016{return (m==WEB && NATIVE_PRIME.swap(false,std::sync::atomic::Ordering::AcqRel)) as u32}
    // Internal render callback, not an OS message. Input and the page stack
    // must only be changed here, never on the GameUI script thread.
    if msg==0x8018 {return web_route()}
    if msg==0x8017 {
        if m!=WEB {return 0}
        if key!=0 {take_game_back(true);return 0}
        // Acquire the input owner before consuming the pending edge. On a
        // busy frame it must remain available until its normal expiry.
        let Ok(mut input)=INPUT.try_lock() else{return 0};
        if !take_game_back(false) || !game_back_allowed() {return 0}
        trace("game back consumed");
        input.back();
        return 1;
    }
    if m == OFF || (msg != 8 && !focus()) {
        return 0;
    }
    let Ok(mut a) = INPUT.lock() else { return 0 };
    match msg {
        8 => {
            CURSOR.store(0, Relaxed);
            a.clear_route();
            a.hover = false;
            a.selected_by_mouse = false;
            a.old = 0;
            a.old_keys = 0;
            a.stick = 0;
            a.pad_click = false;
            a.pending = 0;
            a.last_mouse = None;
            if a.pressed {
                a.click(false)
            }
            return 0;
        }
        0x20 if (p & 65535) == 1 => {
            unsafe { SetCursor(0) };
            return 1;
        }
        0x200 if m != WEB => return 0,
        0x200 => {
            let mut r = Rect::default();
            if unsafe { GetClientRect(hwnd, &mut r) } == 0 {
                return 0;
            }
            let x = p as i16 as i32;
            let y = (p >> 16) as i16 as i32;
            let old = a.last_mouse.replace((x, y));
            // Ignore focus/warp notifications without movement. Do not select by stale position.
            if old.is_none() || !a.pressed && old.is_some_and(|(a, b)| (a - x).abs() + (b - y).abs() < 2) {
                return 1;
            }
            if old != Some((x, y)) && r.right > 0 && r.bottom > 0 {
                let xx = x as f32 / r.right as f32;
                let yy = y as f32 / r.bottom as f32;
                let speed=(SPEED.load(Relaxed)&0xffff) as f32*0.01;
                let dx = mouse_target(xx,1100.,512.,speed)-a.x;
                let dy = mouse_target(yy,1390.,1024.,speed)-a.y;
                a.point(dx, dy);
            }
            return 1;
        }
        0x201 if a.selected_by_mouse && a.target.is_some() => {
            a.pending |= A;
            return 1;
        }
        0x201 if m == PICK && a.hover => {
            a.launch();
            return 1;
        }
        0x201 if m == WEB => {
            a.click(true);
            return 1;
        }
        0x202 if m == WEB && !a.pad_click => {
            a.click(false);
            return 1;
        }
        0x204 if m == WEB => {
            a.event("rightClick");
            return 1;
        }
        0x204 if m == PICK => {
            a.pending |= B;
            return 1;
        }
        0x205 if m >= PICK => return 1,
        0x20a if m == WEB => {
            a.wheel(-((key >> 16) as i16 as i32) * 3 / 2);
            return 1;
        }
        // A short keyboard tap can land between the 8ms pad polls.
        // Latch only directions into the extra slot and commands on that slot;
        // every other stock home-grid event still belongs to the title.
        0x100 if m == GRID || m == PICK => {
            let action = match key {
                0x25 => LEFT,
                0x26 => UP,
                0x27 => RIGHT,
                0x28 => DOWN,
                0x0d | 0x10 => A,
                0x52 | 0x1b | 0x08 => B,
                _ => 0,
            };
            if p & (1 << 30) == 0 && action != 0 {
                let hits = m == PICK
                    || a.target.is_some()
                    || GRID_DATA
                        .lock()
                        .ok()
                        .is_some_and(|g| g.focus.is_some_and(|id| reaches(id, g.slot, action)));
                if hits && !RELEASE.load(Relaxed) && a.old_keys & action == 0 {
                    a.pending |= action;
                    return 1;
                }
            }
        }
        // ReShade has already resolved Ctrl on the game window. Reading it
        // again on the render thread is unreliable while gameplay is blocked.
        0x8014 if m == WEB => {
            match key {
                0x4c => send("address"),
                0x54 => send("newTab"),
                _ => {
                    if let Some(cmd) = shortcut(key) {
                        if FLAGS.load(Relaxed) & 1 != 0 || matches!(key, 0x41 | 0x43) {
                            send(cmd);
                        }
                    }
                }
            }
            return 1;
        }
        0x8015 if m == WEB => return FLAGS.load(Relaxed) & 1,
        0x100 if m == WEB => {
            let first = p & (1 << 30) == 0;
            let edit = FLAGS.load(Relaxed) & 1 != 0;
            if first && unsafe { GetKeyState(0x11) } < 0 && unsafe { GetKeyState(0x12) } >= 0 {
                if let Some(cmd) = shortcut(key) {
                    if edit || key == 0x43 || key == 0x41 {
                        send(cmd);
                    }
                    return 1;
                }
            }
            match key {
                0x1b if first => a.back(),
                0x4c if first && unsafe { GetKeyState(0x11) } < 0 => send("address"),
                0x54 if first && unsafe { GetKeyState(0x11) } < 0 => send("newTab"),
                0x52 if !edit && first => a.back(),
                // In WEB a stale frame is never permission to navigate away.
                // The UI thread validates focus in command order, after the click.
                0x08 => send("erase"),
                0x09 if first => send("tab"),
                0x0d if first && edit => send("enter"),
                0x0d | 0x10
                    if first && !edit && ms().saturating_sub(OPENED.load(Relaxed)) > 230 =>
                {
                    a.click(true);
                    a.click(false);
                }
                0x24 if !edit && first => send("home"),
                0x74 if !edit && first => send("reload"),
                0x25 if edit => send("caretLeft"),
                0x27 if edit => send("caretRight"),
                0x2e if edit => send("delete"),
                0x21 | 0x26 if !edit => a.wheel(if key == 0x21 { -550 } else { -185 }),
                0x22 | 0x28 if !edit => a.wheel(if key == 0x22 { 550 } else { 185 }),
                0x25 if first && !edit => send("back"),
                0x27 if first && !edit => send("forward"),
                0x70..=0x7b => return 0,
                _ => {}
            }
            return 1;
        }
        0x102 if m == WEB => {
            if (32..=65535).contains(&key) && key != 127 {
                send(format!("char {key}"));
            }
            return 1;
        }
        0x101 if m == WEB && !(0x70..=0x7b).contains(&key) => return 1,
        _ => {}
    }
    0
}

// Optional, in-process iFruitDeck V1 protocol. No network, URLs, paths or images
// in the VISE-facing catalog. VISE owns the entire home screen while leased.
use std::sync::atomic::Ordering::{Acquire,Release};
#[derive(Clone,Copy)]
#[repr(C)]
struct NativeTile { id:[u8;33], label:[u8;81], icon:[u8;12] }
#[derive(Clone,Copy)]
#[repr(C)]
pub struct NativeCatalog { bytes:u32, revision:u32, count:u32, tiles:[NativeTile;6] }
const EMPTY_TILE:NativeTile=NativeTile{id:[0;33],label:[0;81],icon:[0;12]};
static NATIVE_CAT:Mutex<NativeCatalog>=Mutex::new(NativeCatalog{
    bytes:std::mem::size_of::<NativeCatalog>() as u32,revision:0,count:0,tiles:[EMPTY_TILE;6]});
// Only the script thread can install real slots. Edits change NATIVE_CAT
// immediately, but positions only change after the script's SetGrid ack.
// Take NATIVE_CAT before SHOWN_GRID, never the reverse.
struct ShownGrid { catalog:NativeCatalog, retired:u8 }
static GRID_PENDING:AtomicBool=AtomicBool::new(false);
#[unsafe(no_mangle)]
pub extern "system" fn DeckGridPending()->i32{
    (native_home() && GRID_PENDING.load(Acquire)) as i32
}
static SHOWN_GRID:Mutex<Option<ShownGrid>>=Mutex::new(None);
impl ShownGrid {
    fn resolve(&self,slot:u32,latest:&NativeCatalog)->Option<u32>{
        if slot>=self.catalog.count || self.retired & (1u8<<slot)!=0 {return None}
        let id=self.catalog.tiles[slot as usize].id;
        if self.catalog.tiles[..self.catalog.count as usize].iter().filter(|t|t.id==id).count()!=1{return None}
        let mut candidates=latest.tiles[..latest.count as usize].iter().enumerate().filter(|(_,t)|t.id==id);
        let index=candidates.next()?.0;
        if candidates.next().is_some(){return None}
        Some(index as u32)
    }
    fn invalidate_missing(&mut self,latest:&NativeCatalog){
        for slot in 0..self.catalog.count {
            if self.resolve(slot,latest).is_none(){self.retired|=1u8<<slot;}
        }
    }
}
static NATIVE_HOME:AtomicBool=AtomicBool::new(false);
static LOCAL_EXIT:AtomicU64=AtomicU64::new(0);
static PAD_SEEN:AtomicU64=AtomicU64::new(0);
static NATIVE_PRIME:AtomicBool=AtomicBool::new(false);
// Internal GameUI -> render routing, not an OS event. 0 = exclusive,
// 1 = native navigation isolated, 2 = host menu. One coherent snapshot.
// Expire it if a script tick stalls; never keep sharing on fallback.
static WEB_ROUTE:AtomicU64=AtomicU64::new(0);
fn web_active()->bool {
    native_home() && MODE.load(Relaxed)==WEB && !BACKGROUND.load(Relaxed)
        && ms().saturating_sub(SEEN.load(Relaxed))<180
}
fn web_route()->u32 {
    if host_menu(){return 2}
    let v=WEB_ROUTE.load(Acquire);
    if v==0 || !web_active() || ms().saturating_sub(v>>2)>=150 {
        // Never fall back to exclusive input when a native script tick
        // is missing. Waiting a frame must not stop walking or driving.
        return if native_home(){2}else{0}
    }
    (v&3) as u32
}
// The same B edge may reach us from SDL, the keyboard and the game.
// Prefer the physical path for a short window, then consume a game-only
// edge once. Never reinterpret Backspace or a typing key as navigation.
#[derive(Default)]
struct GameBack {
    session:u64, at:u64, view:u32, local_until:u64,
}
static GAME_BACK:Mutex<GameBack>=Mutex::new(GameBack{session:0,at:0,view:0,local_until:0});
fn clear_game_back(){
    WEB_ROUTE.store(0,Release);
    if let Ok(mut b)=GAME_BACK.lock(){*b=GameBack::default();}
}
fn game_back_allowed()->bool{
    native_home() && MODE.load(Relaxed)==WEB && !BACKGROUND.load(Relaxed)
        && !NATIVE_PRIME.load(Acquire) && FLAGS.load(Relaxed)&1==0
        && ms().saturating_sub(SEEN.load(Relaxed))<180
}
fn offer_game_back(pressed:bool)->i32 {
    let Ok(mut b)=GAME_BACK.try_lock() else{return 0};
    if !pressed || !game_back_allowed() || ms()<PAD_GUARD.load(Acquire){b.at=0;return 0}
    let now=ms();
    if now<b.local_until || (b.at!=0 && now.saturating_sub(b.at)<160) {return 0}
    b.session=GENERATION.load(Relaxed);
    b.view=FLAGS.load(Relaxed)&17;
    b.at=now;
    1
}
fn take_game_back(local:bool)->bool{
    let Ok(mut b)=GAME_BACK.lock() else{return false};
    let now=ms();
    if local {
        if b.at!=0 {trace("game back local veto");}
        b.at=0;b.local_until=now+55;return false
    }
    if b.at==0{return false}
    let age=now.saturating_sub(b.at);
    if age>=160 || b.session!=GENERATION.load(Relaxed) || b.view!=(FLAGS.load(Relaxed)&17)
        || !game_back_allowed(){trace("game back expired or stale");b.at=0;return false}
    if age<40 || now<b.local_until{return false}
    b.at=0;
    true
}
static NATIVE_WANT:AtomicU64=AtomicU64::new(0);
static NATIVE_DUE:AtomicU64=AtomicU64::new(0);
// High word: catalogue revision. Low word: 1-based slot + optional flag.
// Only the delayed menu path can be cancelled; GameUI events take priority.
const MENU_TICKET:u64=1<<31;
fn cancel_menu_ticket(revision:u32) {
    let _=NATIVE_WANT.fetch_update(std::sync::atomic::Ordering::AcqRel,Acquire,|t|{
        (t & MENU_TICKET != 0 && t>>32==revision as u64).then_some(0)
    });
}
fn native_home()->bool {NATIVE_HOME.load(Acquire)}
#[unsafe(no_mangle)]
pub extern "system" fn DeckPublishV2(data:*const u8,bytes:i32,atlas:*const u8,length:i32,png:*const u8,packed:i32)->i32{
    const STRIDE:usize=126;
    if data.is_null() || bytes<=0 || bytes as usize>STRIDE*6 || bytes as usize%STRIDE!=0 {return 0}
    // SAFETY: the C# host lends an exact-length pinned array until return.
    let raw=unsafe{std::slice::from_raw_parts(data,bytes as usize)};
    let mut list=[EMPTY_TILE;6];
    for (i,tile) in raw.chunks_exact(STRIDE).enumerate(){
        let mut fields=[&mut list[i].id[..],&mut list[i].label[..],&mut list[i].icon[..]];
        let mut offset=0;
        for field in &mut fields {
            let b=&tile[offset..offset+field.len()];offset+=field.len();
            let Some(n)=b.iter().position(|v|*v==0) else{return 0};
            let Ok(s)=std::str::from_utf8(&b[..n]) else{return 0};
            if n==0 || s.chars().any(char::is_control) {return 0}
            field[..n].copy_from_slice(&b[..n]);
        }
    }
    let count=bytes as usize/STRIDE;
    if length as usize!=count*ATLAS || atlas.is_null() || png.is_null() ||
       packed<4 || packed as usize>count*(4+320*1024) {return 0}
    // The host decision precedes managed catalogue startup. Shared GameUI
    // consumes RGBA for every tile. Private 0.5.2 retains its PNG format.
    let mut rest=unsafe{std::slice::from_raw_parts(png,packed as usize)};
    let mut images=Vec::with_capacity(count);
    for tile in &list[..count] {
        if rest.len()<4{return 0}
        let n=u32::from_le_bytes(rest[..4].try_into().unwrap()) as usize;
        rest=&rest[4..];
        if n>rest.len() || n>320*1024{return 0}
        if SHARED.load(Acquire) {
            if n!=RGBA_LEN{return 0}
        }else if n!=0 && (n<33 || !tile.icon[..11].iter().all(u8::is_ascii_hexdigit) ||
            !rest.starts_with(b"\x89PNG\r\n\x1a\n") || rest[16..24]!=[0,0,1,0,0,0,1,0]) {return 0}
        images.push(Arc::new(rest[..n].to_vec()));
        rest=&rest[n..];
    }
    if !rest.is_empty(){return 0}
    let Ok(mut cat)=NATIVE_CAT.lock() else{return 0};
    let Ok(mut native_art)=NATIVE_ART.lock() else{return 0};
    if DeckTiles(atlas,length)!=1{return 0}
    *native_art=images;
    cat.revision=cat.revision.wrapping_add(1).max(1);
    cat.count=(bytes as usize/STRIDE) as u32;cat.tiles=list;
    if let Ok(mut shown)=SHOWN_GRID.lock(){
        if let Some(grid)=shown.as_mut(){grid.invalidate_missing(&cat);}
    }
    NATIVE_WANT.store(0,Release);
    reset_landing();
    1
}
static NATIVE_ART:Mutex<Vec<Arc<Vec<u8>>>>=Mutex::new(Vec::new());
// A favicon is not a topology change. Copy only one tile, checking
// the expected stable id and token before publishing a new revision.
#[unsafe(no_mangle)]
pub extern "system" fn DeckUpdateTileV2(index:i32,identity:*const u8,bytes:i32,
    atlas:*const u8,length:i32,png:*const u8,size:i32)->i32{
    if !(1..6).contains(&index)||bytes!=57||length as usize!=ATLAS||
       !(33..=320*1024).contains(&size)||identity.is_null()||atlas.is_null()||png.is_null(){return 0}
    // The managed caller pins all three arrays only for this call.
    let fields=unsafe{std::slice::from_raw_parts(identity,57)};
    let art=unsafe{std::slice::from_raw_parts(png,size as usize)};
    if fields[56]!=0 || !fields[45..56].iter().all(u8::is_ascii_hexdigit){return 0}
    if SHARED.load(Acquire) {
        if art.len()!=RGBA_LEN{return 0}
    }else if !art.starts_with(b"\x89PNG\r\n\x1a\n") || art[16..24]!=[0,0,1,0,0,0,1,0]{return 0}
    let i=index as usize;
    let bitmap=Arc::new(unsafe{std::slice::from_raw_parts(atlas,ATLAS)}.to_vec());
    let picture=Arc::new(art.to_vec());
    let Ok(mut cat)=NATIVE_CAT.lock() else{return 0};
    if i>=cat.count as usize||cat.tiles[i].id!=fields[..33]||cat.tiles[i].icon!=fields[33..45]{return 0}
    let Ok(mut native_art)=NATIVE_ART.lock() else{return 0};
    let Ok(mut tiles)=TILES.lock() else{return 0};
    if i>=native_art.len()||i>=tiles.len(){return 0}
    tiles[i]=bitmap;
    native_art[i]=picture;
    cat.tiles[i].icon.copy_from_slice(&fields[45..]);
    cat.revision=cat.revision.wrapping_add(1).max(1);
    NATIVE_WANT.store(0,Release);
    reset_landing();
    1
}
static STAGED:Mutex<Option<(u32,u32,PathBuf)>>=Mutex::new(None);
// VISE only accepts paths under its scripts directory. Lend one generated
// image for the synchronous picture_load and immediately unlink it afterwards.
fn stage_picture(revision:u32,index:u32,remove:bool)->Option<()>{
    use std::{fs,io::Write,os::windows::fs::MetadataExt};
    let mut staged=STAGED.lock().ok()?;
    if remove{
        if !staged.as_ref().is_some_and(|(r,i,_)|(*r,*i)==(revision,index)){return None}
        let (_,_,p)=staged.take()?;
        if fs::remove_file(&p).is_err(){
            // A decoder may hold a final read handle briefly after returning.
            let _=std::thread::Builder::new().name("Deck art cleanup".into()).spawn(move||{
                for delay in [50,200,1000,2500]{
                    std::thread::sleep(std::time::Duration::from_millis(delay));
                    if fs::remove_file(&p).is_ok()||!p.exists(){break}
                }
            });
        }
        return Some(())
    }
    if staged.is_some(){return None}
    let image={
        let cat=NATIVE_CAT.lock().ok()?;
        if revision!=cat.revision||index>=cat.count{return None}
        let art=NATIVE_ART.lock().ok()?;
        art.get(index as usize)?.clone()
    };
    if image.is_empty(){return None}
    let mut dir=HOME_ROOT.get()?.clone();
    for component in ["","scripts","ifruitdeck"]{
        if !component.is_empty(){dir.push(component);}
        let attr=fs::symlink_metadata(&dir).ok()?;
        if !attr.is_dir()||attr.file_attributes()&0x400!=0{return None}
    }
    let path=dir.join(format!("ifd-{}-{revision}-{index}.png",std::process::id()));
    let mut file=fs::File::create_new(&path).ok()?;
    let result=file.write_all(&image);
    drop(file);
    if result.is_err(){let _=fs::remove_file(path);return None}
    *staged=Some((revision,index,path));
    Some(())
}
#[unsafe(no_mangle)]
pub extern "system" fn DeckNativeV2(op:u32,revision:u32,index:u32,out:*mut NativeCatalog)->i32{
    if APP.get().is_none(){return 0}
    if op==24 {return (ms()<RENDER_MENU.load(Acquire)||worldsmith_panel()==3) as i32}
    if op==25 {MASK_STATUS.store(index.min(3),Release);return 1}
    if op==23 {
        // Yield on the grid as well as inside WEB. Invalidate clicks that
        // raced with the overlay, including a queued native app event.
        let busy=index!=0;
        if HOST_MENU.swap(busy,std::sync::atomic::Ordering::AcqRel)!=busy {
            NATIVE_WANT.store(0,Release); LOCAL_EXIT.store(0,Release);
            PAD_SEEN.store(0,Release); clear_game_back(); reset_landing();
        }
        return 1
    }
    if op==22 && (9..=14).contains(&index){HOME_STATUS.store(index as u64,Release);return 1}
    if matches!(op,17|18) && SHARED.load(Acquire){return 0}
    if matches!(op,17|18){return stage_picture(revision,index,op==18).is_some() as i32}
    if host_menu() && matches!(op,2|6|7|8|10|12|15|16|19|20){return 0}
    if op==19{
        let hold=LOCAL_EXIT.load(Acquire);
        if !native_home() || BACKGROUND.load(Relaxed) || ms()>=(hold>>1){return 0}
        return if hold&1!=0 {1}else{2}
    }
    if op==20{
        let t=PAD_SEEN.load(Acquire);
        return (t!=0 && ms().saturating_sub(t)<180 && web_active()) as i32
    }
    if op==12 {return offer_game_back(index==1)}
    if op==9 {
        // A cancelled choice must not survive a busy catalogue.
        cancel_menu_ticket(revision);
        return 1
    }
    // Per-tick, bounded permission for the native phone menu only.
    // Not tied to a catalogue revision: editing a shortcut may change it.
    if op==7 {return web_active() as i32}
    if op==16 {
        return (native_home() && MODE.load(Relaxed)==OFF && !BACKGROUND.load(Relaxed)
            && ms().saturating_sub(SEEN.load(Relaxed))<180) as i32
    }
    if op==13 {
        let stamp=if matches!(index,1|2) && web_active() {
            (ms()<<2) | index as u64
        } else {0};
        WEB_ROUTE.store(stamp,Release);
        return (stamp!=0) as i32
    }
    if op==3 || op==4 || op==11 {
        clear_game_back();
        NATIVE_WANT.store(0,Release);
        reset_landing();
        // Unknown phone state is neither a fresh selection nor a confirmed
        // close. Forget stale input, but keep the current view and lease.
        if op==11 {return 1}
        if native_home(){
            if MODE.load(Relaxed)!=OFF {close_reason(OFF,if op==3 {"gameui"}else{"release"})}
            if op==4 {NATIVE_HOME.store(false,Release);LOCAL_EXIT.store(0,Release);PAD_SEEN.store(0,Release);}
        }
        return 1
    }
    let Ok(cat)=NATIVE_CAT.try_lock() else{return 0};
    if cat.revision==0 || cat.count!=COUNT.load(Relaxed) {return 0}
    if op==0 {
        // The global plugin can tick before CLR startup and the host decision.
        if !SHARED.load(Acquire) && HOME_ROOT.get().is_none(){return 0}
        // SAFETY: the VISE companion supplies an aligned writable NativeCatalog.
        if out.is_null()||unsafe{(*out).bytes}!=cat.bytes{return 0}
        unsafe{out.write(*cat)};
        return 1
    }
    if revision!=cat.revision{return 0}
    if op==21 && native_home(){GRID_PENDING.store(index!=0,Release);return 1}
    if op==14 && native_home() && matches!(MODE.load(Relaxed),OFF|WEB) {
        // Physical registrations may differ from the latest logical order.
        if out.is_null() || index==0 || index>cat.count{return 0}
        let actual=unsafe{*out};
        if actual.bytes!=cat.bytes || actual.count!=index || actual.revision!=revision{return 0}
        for (i,tile) in actual.tiles[..index as usize].iter().enumerate(){
            if actual.tiles[..i].iter().any(|t|t.id==tile.id) ||
               !cat.tiles[..cat.count as usize].iter().any(|t|t.id==tile.id){return 0}
        }
        let Ok(mut shown)=SHOWN_GRID.lock() else{return 0};
        *shown=Some(ShownGrid{catalog:actual,retired:0});
        STARTUP_UNTIL.store(0,Release);
        NATIVE_WANT.store(0,Release);
        reset_landing();
        return 1
    }
    let (op,index)=if op==15 {
        let Ok(shown)=SHOWN_GRID.try_lock() else{return 0};
        let Some(mapped)=shown.as_ref().and_then(|g|g.resolve(index,&cat)) else{return 0};
        (2,mapped)
    } else {(op,index)};
    match op {
        1=>{
            let Ok(mut state)=INPUT.try_lock() else{return 0};
            if MODE.load(Relaxed)>=PICK{return 0}
            reset_landing();
            let Ok(mut shown)=SHOWN_GRID.try_lock() else{return 0};
            *shown=None;
            GRID_PENDING.store(false,Release);
            NATIVE_HOME.store(true,Release);
            // Acquire precedes picture decoding. Do not expose the fallback
            // while GameUI retries an incomplete first registration.
            // Keep the original bounded bootstrap grace period until SetGrid.
            NATIVE_WANT.store(0,Release);
            *state=Input::new();
            if MODE.load(Relaxed)!=OFF{close_reason(OFF,"acquire")}
            RELEASE.store(false,Relaxed);CURSOR.store(0,Relaxed);
            ROOM.store(6,Relaxed);
            1
        }
        2|8 if native_home() && index<cat.count && !BACKGROUND.load(Relaxed) && MODE.load(Relaxed)==OFF=>{
            // This catalogue guard also serializes consumers and deadline changes.
            let previous=NATIVE_WANT.load(Acquire);
            if previous!=0 && (op!=2 || previous & MENU_TICKET==0){return 0}
            let now=ms();
            let mut ticket=((revision as u64)<<32)|(index+1) as u64;
            if op==8 {
                let Ok(l)=LANDING.try_lock() else{return 0};
                if !l.armed || l.stable(revision,now)!=index+1{return 0}
                ticket|=MENU_TICKET;
            }
            NATIVE_DUE.store(now+if op==8 {140}else{800},Release);
            NATIVE_WANT.compare_exchange(previous,ticket,
                std::sync::atomic::Ordering::AcqRel,Acquire).is_ok() as i32
        }
        5=>if MODE.load(Relaxed)==WEB{2}else{1},
        6|10 if native_home() && MODE.load(Relaxed)==OFF && !BACKGROUND.load(Relaxed)
             && NATIVE_WANT.load(Acquire)==0 => {
            let Ok(mut l)=LANDING.try_lock() else{return 0};
            let tile=l.stable(revision,ms());
            if op==10 {l.armed=tile!=0;}
            tile as i32
        }
        _=>0
    }
}
// Hot path: use only the current phone crop, never the player's screen or wallpaper.
// Return a 1-based index, never a guessed slot. GameUI events stay authoritative.
#[derive(Default)]
struct Landing {
    key:usize, rev:u32, tile:u32, hits:u8, at:u64, armed:bool,
}
impl Landing {
    fn sample(&mut self, key:usize, rev:u32, tile:u32, now:u64) {
        let repeat=self.key==key && self.rev==rev && self.tile==tile && now.saturating_sub(self.at)<=140;
        // Moving away and back between two script ticks also cancels Accept.
        self.armed &= repeat;
        self.hits=if repeat {self.hits.saturating_add(1)} else {1};
        self.key=key; self.rev=rev; self.tile=tile; self.at=now;
    }
    fn stable(&self, revision:u32, now:u64)->u32 {
        if self.hits>=2 && self.rev==revision && now.saturating_sub(self.at)<=140 {self.tile}else{0}
    }
}
static LANDING:Mutex<Landing>=Mutex::new(Landing{key:0,rev:0,tile:0,hits:0,at:0,armed:false});
fn reset_landing(){
    if let Ok(mut l)=LANDING.lock(){*l=Landing::default();}
}
fn symbol_matches(b:&[u8], pos_id:usize, icon:&[u8;12])->bool {
    let symbol=&icon[..icon.iter().position(|v| *v==0).unwrap_or(12)];
    // Generated tokens start with the disc colour. Sample its perimeter,
    // never assume a white glyph inside a site or user picture.
    if symbol.len()==11 && symbol.iter().all(u8::is_ascii_hexdigit){
        // Full-bleed photos have no colour rim. Compare five luminance
        // samples against the immutable signature published with that tile.
        if symbol[0]==b'F' {
            let (x,y)=pos(pos_id);
            let mut ok=0;
            for (i,(dx,dy)) in [(-22,-18),(22,-18),(-22,18),(22,18),(0,0)].into_iter().enumerate(){
                let p=pixel(b,(x as i32+dx) as usize,(y as i32+dy) as usize);
                let l=(3*p[0]+6*p[1]+p[2])/160;
                let expected=(symbol[i+1] as char).to_digit(16).unwrap_or(30) as i32;
                if (l-expected).abs()<=3 {ok+=1;}
            }
            return ok>=3
        }
        let Some(value)=std::str::from_utf8(&symbol[..6]).ok().and_then(|v|u32::from_str_radix(v,16).ok()) else{return false};
        let rgb=[(value>>16) as i32,((value>>8)&255) as i32,(value&255) as i32];
        let (x,y)=pos(pos_id);
        let mut hits=0;
        for (dx,dy) in [(33,4),(30,14),(4,37),(12,34)] {
            for i in [-1,1]{for j in [-1,1]{
                let p=pixel(b,(x as i32+dx*i) as usize,(y as i32+dy*j) as usize);
                if (0..3).all(|c|(p[c]-rgb[c]).abs()<=61){hits+=1}
            }}
        }
        return hits>=10
    }
    let rgb=match symbol {
        b"globe"=>[35,113,215], b"paper"=>[48,164,222], b"note"=>[27,31,46],
        b"play"=>[226,31,50], b"letter"=>[62,98,153], _=>return false,
    };
    let (x,y)=pos(pos_id);
    let mut base=0;
    for (a,j) in [(28,8),(6,31),(21,22)] {
        for i in [-1,1] {for k in [-1,1] {
            let p=pixel(b,(x as i32+i*a) as usize,(y as i32+k*j) as usize);
            let d=p[0].abs_diff(rgb[0])+p[1].abs_diff(rgb[1])+p[2].abs_diff(rgb[2]);
            if d<=72 {base+=1}
        }}
    }
    if base<9{return false}
    let white=|a:i32,j:i32| pixel(b,(x as i32+a) as usize,(y as i32+j) as usize)
        .iter().all(|v|*v>=204);
    let near=|a:i32,j:i32| (-2..=2).any(|dx|(-2..=2).any(|dy|white(a+dx,j+dy)));
    match symbol {
        b"globe"=>[-17,0,17].into_iter().all(|i|near(i,0)) &&
            near(0,15) && near(0,-15) && near(22,0) && near(-22,0),
        b"paper"=>near(-13,-2)&&near(12,-10)&&near(9,8)&&!white(-13,12),
        b"note"=>near(-6,11)&&near(3,-10)&&!white(-11,-12),
        b"play"=>near(-7,-9)&&near(-7,9)&&near(10,0)&&!white(11,-13),
        b"letter"=>near(0,5)&&!white(-20,-12),
        _=>false,
    }
}
fn owned(b:&[u8], cat:&NativeCatalog)->u32 {
    let n=cat.count as usize;
    if !(1..=6).contains(&n){return 0}
    let Some(id)=unique_ring(b) else{return 0};
    if id<10 {return 0}
    let mut winner=0;
    for base in 10..=16-n {
        if !(base..base+n).contains(&id) {continue}
        // A newly queued tail may not have been drawn yet. Require the browser
        // anchor and all entries up to the selected slot, not the pending tail.
        if (0..=id-base).all(|k|symbol_matches(b,base+k,&cat.tiles[k].icon)){
            if winner!=0 {return 0}
            winner=(id-base+1) as u32;
        }
    }
    winner
}
fn observe_landing(key:usize,b:&[u8]){
    if MODE.load(Relaxed)!=OFF || BACKGROUND.load(Relaxed){reset_landing();return}
    let Ok(cat)=NATIVE_CAT.try_lock() else{reset_landing();return};
    // Ring detection follows the visible icons, not an unpublished layout.
    // Return a logical, 1-based slot for the current revision or no match.
    let slot={
        let Ok(shown)=SHOWN_GRID.try_lock() else{reset_landing();return};
        match shown.as_ref(){
            Some(grid)=>owned(b,&grid.catalog).checked_sub(1)
                .and_then(|physical|grid.resolve(physical,&cat)).map_or(0,|idx|idx+1),
            None=>owned(b,&cat),
        }
    };
    if let Ok(mut l)=LANDING.lock(){
        if TRACE.load(Relaxed)&&slot!=l.tile{
            trace(&format!("selection owned={slot} ring={:?}",unique_ring(b)));
        }
        l.sample(key,cat.revision,slot,ms());
    }
}
#[cfg(test)]
#[test]
fn landing_is_local_and_short_lived(){
    let mut l=Landing::default();
    l.sample(1,1,3,10);assert_eq!(l.stable(1,11),0);
    l.sample(1,1,3,20);assert_eq!(l.stable(1,21),3);
    assert_eq!(l.stable(2,21),0);assert_eq!(l.stable(1,161),0);
    l.sample(2,1,3,22);assert_eq!(l.stable(1,22),0);
    l.sample(2,1,1,24);assert_eq!(l.stable(1,25),0);
    l.sample(2,1,1,32);assert_eq!(l.stable(1,32),1);
    l.sample(2,1,0,35);assert_eq!(l.stable(1,35),0);
}

fn consume_native(){
    if !native_home() || host_menu() || BACKGROUND.load(Relaxed) || MODE.load(Relaxed)!=OFF{return}
    let ticket=NATIVE_WANT.load(Acquire);
    if ticket==0{return}
    let Ok(mut input)=INPUT.try_lock() else{return};
    let Ok(cat)=NATIVE_CAT.try_lock() else{return};
    if NATIVE_WANT.compare_exchange(ticket,0,std::sync::atomic::Ordering::AcqRel,Acquire).is_err()
        || !native_home() || ms()>NATIVE_DUE.load(Acquire) || ticket>>32!=cat.revision as u64{return}
    let index=((ticket & !MENU_TICKET) as u32).wrapping_sub(1);
    if index>=cat.count{return}
    if ticket & MENU_TICKET!=0 {
        // observe_landing already sampled this exact frame. Do not infer
        // intent from the previous surface after a texture change or pause.
        let Ok(l)=LANDING.try_lock() else{return};
        if !l.armed || l.stable(cat.revision,ms())!=index+1{return}
    }
    if host_menu() || BACKGROUND.load(Relaxed) || MODE.load(Relaxed)!=OFF{return}
    *input=Input::new();
    ACTIVE.store(index,Relaxed);
    reset_landing();
    NATIVE_PRIME.store(true,Release);
    CURSOR.store(0,Relaxed);
    open();
}

include!("../tests/pad.rs");
