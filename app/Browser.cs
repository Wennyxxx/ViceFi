// Browser module for iFruitDeck / x64 / .NET Framework 4.8.
// Native plugin session: typed commands and borrowed pixels. Stdio only for the QA driver.
// No remote debug port, account API, desktop capture or global keyboard hook.
using System;
using System.IO;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class Phone : Form {
    string Home {get{return Environment.GetEnvironmentVariable("DECK_PROBE")??"https://example.org/";}}
    const int W=512,H=1024,Bar=76;
    WebView2 parent;
    WebView2 web=new WebView2();
    readonly Timer clock=new Timer{Interval=15};
    readonly Stopwatch age=Stopwatch.StartNew();
    readonly string mode;
    readonly bool test, fixture, albumTest;
    readonly Stream stream;
    readonly byte[] pixels=new byte[W*H*4];
    readonly byte[] lead=new byte[]{80,68,1,0};
    MemoryStream encoded=new MemoryStream(350000);
    readonly Bitmap fallback=new Bitmap(W,H,PixelFormat.Format32bppArgb);
    string status=Tr("Загрузка…","Loading…");
    IntPtr cap;
    bool busy, ready, editing, success, forceStill, pointerDown;
    int frames, live, fallbackFrames, first, lastTx, busyUntil, statusCode, nextCheck;
    int ms { get {return (int)age.ElapsedMilliseconds;} }
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("FrameSource.dll",ExactSpelling=true)] static extern IntPtr BeginView(IntPtr hwnd);
    [DllImport("FrameSource.dll",ExactSpelling=true)] static extern int NextView(IntPtr s,[Out]byte[] bytes,int capacity);
    [DllImport("FrameSource.dll",ExactSpelling=true)] static extern void EndView(IntPtr s);
    [STAThread] internal static int TestMain(string[] args) {
        if(args.Length==1&&args[0]=="--catalog")return CatalogTest();
        if(args.Length==1&&args[0]=="--policy"){
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
            return PolicyTest();
        }
        if(args.Length!=1 || Array.IndexOf(new[]{"--layout","--phone","--keys-fixture","--probe","--bench","--fixture","--album-fixture"},args[0])<0)return 2;
        SetProcessDPIAware();
        if(args[0]=="--probe"||args[0]=="--bench")Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using(var p=new Phone(args[0]))Application.Run(p);
        return Environment.ExitCode;
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    internal Phone(string entry,ulong id=0){
        session=id;
        mode=entry;
        test=entry=="--layout"||entry=="--probe"||entry=="--bench";albumTest=entry=="--album-fixture";fixture=entry=="--keys-fixture"||entry=="--layout"||albumTest||entry=="--bench"||entry=="--fixture";
        if(!test&&session==0) stream=Console.OpenStandardOutput();
        Text="ViceFi";
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.FromArgb(21,27,30);ForeColor=Color.White;
        ClientSize=new Size(W,H);StartPosition=FormStartPosition.Manual;
        Location=new Point(SystemInformation.VirtualScreen.Left-W-150,SystemInformation.VirtualScreen.Top);
        ShowInTaskbar=false;
        web.Bounds=new Rectangle(0,0,W,H-Bar);
        web.DefaultBackgroundColor=BackColor;
        Controls.Add(web);
        Paint+=(s,e)=>BrowserBar(e.Graphics);
        Shown+=async (s,e)=>await Init();
        FormClosed+=(s,e)=>{clock.Stop();DropCapture();ClearShot();ClearStaged();foreach(var pic in keyPictures.Values)pic?.Dispose();keyPictures.Clear();};
        clock.Tick+=async(s,e)=>{
            if(Expired){clock.Stop();Close();return;}
            Pulse();
            try{if(Watch())await Send();}
            catch(Exception ex){Log("tick "+ex.GetType().Name);NoteDelay();}
        };
    }
    void DropCapture(){if(cap!=IntPtr.Zero){EndView(cap);cap=IntPtr.Zero;}}
    void Wake(){busyUntil=ms+700;forceStill=true;}
    int editRequest,checkingForInput;
    void SetEdit(bool on){++editRequest;if(editing==on)return;editing=on;Invalidate();Wake();}
    const string FieldLookup=@"let e=document.activeElement;
        for(let i=0;i<16 && e;i++){
            let next=e.shadowRoot?.activeElement;
            if(!next && e.tagName==='IFRAME')next=e.contentDocument?.activeElement;
            if(!next||next===e)break;
            e=next;
        }";
    async Task Blur(){
        if(!ready)return;
        SetEdit(false);
        try{await Bounded(web.CoreWebView2.ExecuteScriptAsync("(()=>{"+FieldLookup+"e?.blur();})()"),650);}
        catch(Exception){if(!IsDisposed)SetEdit(false);}
    }
    async Task CheckEdit(){
        if(!ready||IsDisposed)return;
        int request=++editRequest,epoch=generation;
        var owned=web;
        var yes=await Bounded(owned.CoreWebView2.ExecuteScriptAsync("(()=>{"+FieldLookup+"return !!(e && (e.isContentEditable || e.matches('textarea:not([readonly],[disabled]),input:not([readonly],[disabled],[type=button],[type=checkbox],[type=radio],[type=submit],[type=file],[type=hidden],[type=image],[type=range],[type=color],[type=reset])')));})()"),800);
        if(!IsDisposed&&owned==web&&epoch==generation&&request==editRequest&&!paused){
            SetEdit(yes=="true");if(!editing&&PageKeys)Dismiss();
        }
    }
    internal static string ProfilePath(string root){return Path.Combine(root,"iFruitDeck","Browser","WebView");}
    internal bool rescueHome;
    int lastDelivered,lastTick,watchEpoch=-1,watchStart,deadlineMisses,rendererPing;
    bool pingInFlight,recaptured;
    int suspectSince;
    void NoteDelay(){
        if(Expired||paused||recovering||dialog||!ready||IsDisposed)return;
        if(suspectSince==0)suspectSince=ms;
        if(!pingInFlight)rendererPing=ms;
        forceStill=true;
    }
    void RefreshSurface(){
        // No navigate/reload: leave forms, history and the JS heap intact.
        recaptured=true;forceStill=true;nextMediaFrame=0;
        try{
            DropCapture();
            if(web.CoreWebView2.IsSuspended)web.CoreWebView2.Resume();
            web.Invalidate();Invalidate();
            captureOnDocument=true;Wake();
        }catch(Exception){forceStill=true;}
    }
    void ResetWatch(){
        lastDelivered=lastTick=watchStart=ms;watchEpoch=generation;deadlineMisses=0;
        suspectSince=0;recaptured=false;rendererPing=ms+2600;
    }
    // A transmitted loading card is not evidence that the renderer is alive.
    // Probe only settled web content; stationary pages need not change pixels.
    bool Watch(){
        if(session==0)return true;
        int now=ms;
        if(!ready||recovering||paused||dialog||!VisibleSession(session)){
            ResetWatch();return ready&&!recovering&&!paused;
        }
        if(generation!=watchEpoch||unchecked(now-lastTick)>3000)ResetWatch();
        lastTick=now;
        if(sheet!=Sheet.None&&!PageKeys){ResetWatch();return true;}
        int gap=unchecked(now-lastDelivered);
        bool stuck=!settled&&!Waiting&&unchecked(now-watchStart)>12000;
        bool slow=gap>6500||stuck||deadlineMisses>=2;
        if(!slow&&deadlineMisses==0&&gap<1800){recaptured=false;suspectSince=0;}
        if(slow&&suspectSince==0)suspectSince=now;
        if(slow&&!busy&&!recaptured){RefreshSurface();return true;}
        if(recaptured&&unchecked(now-suspectSince)>7000&&
            ((deadlineMisses>=3&&gap>6500)||deadlineMisses>=4||gap>22500||stuck)){
            Stall("sustained");return false;
        }
        if(!pingInFlight&&unchecked(now-rendererPing)>=0&&(success||slow)&&
           !Waiting&&!Interrupted&&web!=null&&!web.IsDisposed){
            rendererPing=now+3200;
            _=ProbeRenderer(web,generation,session);
        }
        return true;
    }
    async Task ProbeRenderer(WebView2 owner,int epoch,ulong id){
        pingInFlight=true;
        bool ok=false;
        try{ok=await Bounded(owner.CoreWebView2.ExecuteScriptAsync("1"),2600)=="1";}
        catch(Exception){}
        finally{pingInFlight=false;}
        if(Expired||IsDisposed||paused||recovering||dialog||id!=session||
            owner!=web||generation!=epoch||(sheet!=Sheet.None&&!PageKeys)||!VisibleSession(id))return;
        if(ok)deadlineMisses=0;
        else{deadlineMisses++;if(suspectSince==0)suspectSince=ms;}
    }
    void Stall(string why){
        if(!DeckMode||Expired||IsDisposed||paused||recovering||session==0||!IsAlive(session))return;
        Log("watchdog "+why);
        if(web==null||web.IsDisposed){Failure=3;Close();return;}
        OnFailure(web,CoreWebView2ProcessFailedKind.RenderProcessUnresponsive,true);
    }
    // UI-thread recovery. Never access the failed control's CoreWebView2.
    string viewFolder;
    bool recovering,attemptedRecovery;
    int lastRecovery;
    TaskCompletionSource<bool> processExit;
    async Task OpenEngine(string folder){
        var opts=new CoreWebView2EnvironmentOptions();
        // One options path for initial load and process recovery. The user
        // switch changes the extension, never the environment or data folder.
        opts.ScrollBarStyle=CoreWebView2ScrollbarStyle.FluentOverlay;
        extensionApi=false;
        try{opts.AreBrowserExtensionsEnabled=true;extensionApi=true;}
        catch(NotImplementedException){Log("Extensions unavailable on this runtime");}
        catch(System.Runtime.InteropServices.COMException){Log("No extension options");}
        var next=await Bounded(CoreWebView2Environment.CreateAsync(null,folder,opts),6200);
        if(IsDisposed)return;
        viewFolder=folder;
        engine=next;
        blockerStarted=blockerReady=blockerBusy=blockerError=false;
        ++blockerTicket;
        var signal=processExit=new TaskCompletionSource<bool>();
        next.BrowserProcessExited+=(s,e)=>signal.TrySetResult(true);
    }
    void OnFailure(WebView2 owned,CoreWebView2ProcessFailedKind kind,bool confirmed=false){
        bool all=kind==CoreWebView2ProcessFailedKind.BrowserProcessExited;
        if(IsDisposed||Disposing||recovering||owned.IsDisposed)return;
        bool hung=kind==CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
        if(!all&&!hung&&kind!=CoreWebView2ProcessFailedKind.RenderProcessExited)return;
        if(Expired||(hung&&(paused||dialog||!ready||!VisibleSession(session)||owned!=web)))return;
        if(hung&&!confirmed){NoteDelay();return;}
        if(!DeckMode||paused||!ready||session==0||!IsAlive(session)){
            if(all||web==owned)BeginInvoke(new Action(()=>{if(!IsDisposed)Close();}));
            return;
        }
        if(!all&&owned!=web){
            BeginInvoke(new Action(()=>{
                if(IsDisposed||recovering||owned.IsDisposed)return;
                if(owned==web){OnFailure(owned,kind);return;}
                foreach(var t in tabs)if(t.view==owned){Discard(t);t.asleep=false;}
            }));
            return;
        }
        if(!all&&parent!=null&&web==owned){
            int stamp=generation;
            BeginInvoke(new Action(()=>{
                if(!IsDisposed&&!Expired&&!paused&&parent!=null&&generation==stamp&&web==owned){
                    try{ReturnToParent();ResetWatch();Hint(Tr("Окно не ответило","Window not responding"));}
                    catch(Exception){Failure=3;Close();}
                }
            }));
            return;
        }
        var dest=active;
        var state=DeviceFor(web);
        bool recent=attemptedRecovery&&unchecked(ms-lastRecovery)<60000;
        bool retry=!recent&&!rescueHome&&dest!=null&&dest.view==web&&parent==null&&!dest.incognito&&
            success&&settled&&!editing&&!blocked&&!dialog&&sheet==Sheet.None&&
            !state.inFlight&&state.issue==null&&state.canRefresh&&dest.url!=null&&
            dest.url==state.requestUrl&&CleanLink(dest.url)==dest.url&&Trusted(dest.url)&&CanNavigate(dest.url);
        string target=retry?dest.url:null;
        if(dest!=null){
            dest.retryOnly=!retry&&dest.url!=null;
            dest.retryLink=state.canRefresh&&dest.url!=null&&dest.url==state.requestUrl&&Trusted(dest.url)?dest.url:null;
        }
        RememberSession();CancelHistory();ReleasePointer();
        attemptedRecovery=true;lastRecovery=ms;recovering=true;
        ready=false;success=false;generation++;SetEdit(false);
        var id=session;
        Log("recover "+kind+" safeGet="+retry);
        // Never dispose a control or start another navigation inside a COM callback.
        BeginInvoke(new Action(async ()=>{
            try{
                if(IsDisposed)return;
                await Bounded(Recreate(id,all,dest,target),9500);
                if(IsDisposed)return;
                if(!IsAlive(id)||id!=session){Close();return;}
                ready=true;ResetWatch();
                if(target==null)Hint(Tr("Вкладка сохранена","Tab saved"));
                Invalidate();Wake();
            }catch(Exception ex){
                Log("recovery stopped "+ex.GetType().Name);
                if(!IsDisposed){Failure=3;Close();} // Entry retries once with a fresh, empty local home.
            }finally{recovering=false;}
        }));
    }
    async Task Recreate(ulong id,bool all,Page dest,string target){
        for(int i=0;busy&&i<80&&!IsDisposed;i++)await Task.Delay(12);
        if(IsDisposed||Expired||id!=session||!IsAlive(id))return;
        if(busy)throw new TimeoutException();
        DropCapture();++keyboardEpoch;sheet=Sheet.None;soft=closingPad=gamepad=false;buffer="";
        Dismiss();ClearStaged();blocked=false;trail.Clear();
        // A closed popup and all old controllers must leave the control tree.
        pointerDown=false;
        var broken=web;
        if(broken!=null&&!broken.IsDisposed)try{broken.CoreWebView2.Stop();}catch(Exception){}
        if(parent!=null&&web!=null&&web!=parent){Controls.Remove(web);web.Dispose();}
        parent=null;
        foreach(var t in tabs.ToArray()){
            if(all||t==dest){Discard(t);t.asleep=false;}
        }
        if(web!=null&&!web.IsDisposed){Controls.Remove(web);web.Dispose();}
        web=null;active=null;startedView=true;
        if(dest==null)dest=NewPage();
        if(target!=null)dest.url=target;
        if(all){
            // Environment and control notifications can arrive in either order.
            await Bounded(processExit.Task,1300);
            if(IsDisposed||id!=session||!IsAlive(id))return;
            await OpenEngine(viewFolder);
        }
        if(IsDisposed||id!=session||!IsAlive(id))return;
        await Switch(dest);
    }
    // Only a cold, empty browser tab has a complete local view before WebView2.
    // Use the real panel and the resolved Page; never flash it over a shortcut,
    // restored page or private tab. No second consumer or navigation is started.
    void FirstPanel(Page page){
        if(session==0||page==null||page.incognito||tabs.Count!=1||
           !page.key.StartsWith("tab-")||!string.IsNullOrEmpty(page.url))return;
        try{
            active=page;
            sheet=Sheet.Start;
            Composite();
            if(Publish(0)){
                first=lastTx=ms;frames++;
                Log("local home ms="+ms);
            }
        }finally{
            // Switch must see a cold session so it reuses the configured view.
            sheet=Sheet.None;active=null;
        }
    }
    void ParkCold(){
        // No capture, consumer, timer or private controller has been started.
        // Hand back this blank engine only after the COM callback returns.
        if(IsDisposed||Disposing)return;
        if(Detached==null||Catalog.prefs.memory==0){Close();return;}
        paused=true;clock.Stop();session=0;
        var cb=Detached;Detached=null;
        Log("parked before first navigation");
        cb(this,0);
    }
    bool StartupEnded(){
        if(IsDisposed||Disposing)return true;
        if(session==0||IsAlive(session))return false;
        Close();return true;
    }
    async Task Init(){
        try{
            Catalog.Init(session!=0);
            string folder=session==0||test||fixture||Environment.GetEnvironmentVariable("PD_QA_PROFILE")=="1"?Path.Combine(Environment.CurrentDirectory,"probe-profile"):
                ProfilePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if(Catalog.Isolated)folder=Path.Combine(Catalog.TestRoot,"View");
            if(StartupEnded())return;
            var initial=DeckMode?StartPage():null;
            Pulse();ResetWatch();
            FirstPanel(initial);
            if(StartupEnded())return;
            // Finish the blank controller on its STA even if the local start
            // panel was closed. Never navigate on behalf of an expired session.
            await Bounded(OpenEngine(folder),6800);Pulse();
            if(IsDisposed||Disposing)return;
            await Bounded(CreateView(web,false),6200);Pulse();
            if(IsDisposed||Disposing)return;
            var view=web.CoreWebView2;
            await Bounded(Configure(web),5600);Pulse();
            if(IsDisposed||Disposing)return;
            Log("engine configured ms="+ms);
            ready=true;
            if(session!=0&&!IsAlive(session)){
                BeginInvoke(new Action(ParkCold));
                return;
            }
            // Switch owns capture for browser tabs; the standalone fixtures
            // have no tab and still need their normal capture path.
            if(initial!=null)await Bounded(Switch(initial),8200);
            else StartCapture();
            if(session!=0)_=Consume();else if(!test)_=ReadCommands();
            ResetWatch();clock.Start();
            if(mode=="--layout"){LayoutPage();}
            else if(IsKeyTest){
                view.NavigateToString(@"<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width, initial-scale=1'>
                    <style>body{margin:0;background:#f6f4ed;color:#142d33;font:19px Segoe UI}header{font-weight:bold;font-size:26px;margin:20px}
                    main{padding:18px;height:1760px;display:flex;flex-direction:column;justify-content:end}input{font-size:21px;padding:12px;border:2px solid #006558;border-radius:8px;width:86%}label{margin-bottom:10px}p{margin-top:5px;color:#465D60}</style>
                    <header>Локальная проверка</header><main><label for=note>Заметка</label><input id=note autocomplete=off><p>Только на этом устройстве</p></main>
                    <script>window.addEventListener('resize',()=>window.seen=(window.seen||0)+1);</script>");
            }else if(fixture){
                view.NavigateToString(@"<!doctype html><meta charset=utf-8><meta name='viewport' content='width=device-width, initial-scale=1'><style>body{background:#124735;color:#fff;height:4000px;font:22px sans-serif;margin:0}input,button{display:block;width:360px;height:60px;font-size:21px;margin:12px}#ball{position:absolute;background:orange;top:230px;width:80px;height:100px;animation:b .7s infinite alternate linear}@keyframes b{from{left:10px}to{left:310px}}</style><script>document.addEventListener('click',e=>{window.lastTest=[e.target.tagName,e.clientX,e.clientY]})</script><input placeholder='Fixture' oninput=""this.style.background=({'Привет':'#55dd88','При':'#eebb55','Пр+и':'#77bbff','Пр+':'#ff9999'})[this.value]||'white'""><button onclick=""document.body.style.background='#6321c8'"">Test</button><div id=ball></div><input type=file style='position:absolute;top:380px' onchange=""if(this.files[0]?.name==='fixture.png'||(this.files[0]?.type==='image/jpeg'&&this.files[0].size>0))document.body.style.background='#3355ee'"">");
            }else if(test){current=Catalog.Match(Home);allowedHosts.Add(Domain(Home));await OpenSite(web,Home);}
        }catch(Exception e){Console.Error.WriteLine("iFruitDeck: initialization "+e.GetType().Name);if(session!=0)Failure=3;else Environment.ExitCode=3;Close();}
    }
// A pending WebView callback must not hold the frame producer or the parked
    // session forever. Calls complete on the UI thread; never synchronously wait.
    static async Task Bounded(Task work,int limit=1100){
        if(!work.IsCompleted){
            using(var cancel=new System.Threading.CancellationTokenSource()){
                var wait=Task.Delay(limit,cancel.Token);
                if(await Task.WhenAny(work,wait)!=work&&!work.IsCompleted){
                    ObserveLate(work);
                    throw new TimeoutException();
                }
                cancel.Cancel();
            }
        }
        await work;
    }
    static async Task<T> Bounded<T>(Task<T> work,int limit=1100){
        await Bounded((Task)work,limit);
        return await work;
    }
    static async void ObserveLate(Task work){
        try{await work;}catch(Exception){}
    }
    // One navigation ticket per WebView, so children and background tabs
    // cannot invalidate or complete the active document's load.
    bool Waiting {get{return DeckMode&&!settled&&web!=null&&!web.IsDisposed&&DeviceFor(web).inFlight;}}
    bool Interrupted {get{return DeckMode&&web!=null&&!web.IsDisposed&&DeviceFor(web).issue!=null;}}
    // A non-2xx response can be a real HTML document. Only replace
    // renderer output on an explicit transport failure without HTTP.
    static bool NetworkFailure(CoreWebView2WebErrorStatus reason,int http){
        if(http>=100&&http<=599)return false;
        switch(reason){
            case CoreWebView2WebErrorStatus.ServerUnreachable:
            case CoreWebView2WebErrorStatus.Timeout:
            case CoreWebView2WebErrorStatus.ConnectionAborted:
            case CoreWebView2WebErrorStatus.ConnectionReset:
            case CoreWebView2WebErrorStatus.Disconnected:
            case CoreWebView2WebErrorStatus.CannotConnect:
            case CoreWebView2WebErrorStatus.HostNameNotResolved:return true;
            default:return false;
        }
    }
    void BeginDocument(WebView2 owner,ulong id,string uri){
        var d=DeviceFor(owner);
        d.inFlight=true;d.browserError=false;d.navigation=id;d.due=unchecked(ms+21000);
        d.requestUrl=uri;d.retryUrl=null;d.issue=null;
        if(DeckMode)address=PublicHost(uri)??"ViceFi";
    }
    void Interrupt(string reason,bool stop){
        if(!DeckMode||IsDisposed||web==null||web.IsDisposed)return;
        var d=DeviceFor(web);
        d.retryUrl=d.canRefresh&&d.requestUrl!=null&&CanNavigate(d.requestUrl)?d.requestUrl:null;
        d.inFlight=false;d.navigation=0;d.issue=reason;
        generation++;success=false;settled=true;firstVisible=false;
        status=reason;settleAfter=0;ReleasePointer();hintUntil=0;
        SetEdit(false);
        if(stop)try{web.CoreWebView2.Stop();}catch(Exception ex){Log("stop "+ex.GetType().Name);}
        Wake();
    }
    void ReloadOrStop(){
        if(!ready||web==null||web.IsDisposed||web.CoreWebView2==null)return;
        if(Waiting){Interrupt(Tr("Загрузка остановлена","Loading stopped"),true);return;}
        var d=DeviceFor(web);
        if(d.issue!=null){
            string url=d.retryUrl;
            if(string.IsNullOrEmpty(url)||!CanNavigate(url)){Hint(Tr("Откройте адрес вручную","Open the address manually"));return;}
            // Only replay the exact approved GET. Never assume a POST can be retried.
            web.CoreWebView2.Navigate(url);
            return;
        }
        if(DeckMode&&!d.canRefresh){Hint(Tr("Страница не поддерживает повтор","This page cannot be reloaded"));return;}
        web.Reload();
    }
    bool CanRefresh {get{return web!=null&&!web.IsDisposed&&
        (Waiting||(Interrupted?DeviceFor(web).retryUrl!=null:DeviceFor(web).canRefresh));}}
    bool ChromeInput(string command){
        if(!DeckMode||sheet!=Sheet.None||pointerDown||dialog||!command.StartsWith("down "))return false;
        var fields=command.Split(' ');int x,y;
        if(fields.Length!=3||!int.TryParse(fields[1],out x)||!int.TryParse(fields[2],out y)
            ||x<0||x>=W||y<H-Bar||y>=H)return false;
        Header(x);return true;
    }
    void LoadingCard(Graphics g){
        g.Clear(canvas);
        if(Interrupted){
            LineCenter(g,status,18,380,W-36,74,28,ink);
            LineCenter(g,address,21,455,W-42,52,21,muted);
            LineCenter(g,CanRefresh?Tr("Нажмите ↻ для повтора","Press ↻ to retry"):Tr("Введите другой адрес","Enter a different address"),18,523,W-36,54,20,muted);
        }
        BrowserBar(g);
    }

    WebView2 historyOwner;
    int historyStart,historySettled;
    void CancelHistory(){historyOwner=null;historyStart=0;historySettled=0;}
    void HistorySettled(WebView2 owned){
        if(historyOwner!=owned||owned!=web)return;
        historyOwner=null;historySettled=ms;
        if(parent==null&&active!=null&&active.view==owned&&PublicHost(owned.CoreWebView2.Source)!=null){
            active.url=owned.CoreWebView2.Source;
            address=Domain(active.url);RememberSession();
        }
    }
    static bool IsTikTokLive(string value){
        Uri u;
        return IsTikTokHost(Domain(value))&&Uri.TryCreate(value,UriKind.Absolute,out u)&&
            System.Text.RegularExpressions.Regex.IsMatch(u.AbsolutePath,@"^/(?:@[^/]+/)?live(?:/|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
    // A native child can be discarded without reloading its opener. Within
    // one view, traverse existing history, never Navigate/Reload the feed URL.
    async Task BackFromTikTokLive(WebView2 owner){
        int epoch=generation;
        try{
            string command="(()=>{"+TikTokOrigin+@"
                const live=p=>/^\/(?:@[^/]+\/)?live(?:\/|$)/i.test(p);
                if(!live(location.pathname))return false;
                const nav=window.navigation;
                if(!nav?.currentEntry)return false;
                const entries=nav.entries(),current=nav.currentEntry.index;
                // Keep the LIVE directory as a valid destination when it was
                // the room picker. Skip duplicate room entries and redirects.
                for(let i=current-1;i>=0;i--){
                    const entry=entries[i];
                    if(!entry?.url||entry.index!==i)return false;
                    const u=new URL(entry.url);
                    if(u.origin!==location.origin)return false;
                    if(live(u.pathname)&&!(/^\/live\/?$/i.test(u.pathname)&&!/^\/live\/?$/i.test(location.pathname)))continue;
                    if(current-i<=1)return false;
                    history.go(i-current);return true;
                }
                return false;
            })()";
            var result=await Bounded(owner.CoreWebView2.ExecuteScriptAsync(command),900);
            if(IsDisposed||Expired||paused||owner!=web||owner.IsDisposed||epoch!=generation||historyOwner!=owner)return;
            if(result=="true")return;
            if(!IsTikTokLive(owner.CoreWebView2.Source)||!owner.CanGoBack){CancelHistory();return;}
            owner.GoBack();
        }catch(Exception){
            // A late script may already have traversed. Never issue two Back actions.
            if(!IsDisposed&&owner==web&&historyOwner==owner&&epoch==generation){
                CancelHistory();Hint(Tr("Переход недоступен","Cannot navigate"));
            }
        }
    }
    void Previous(){HistoryStep(false);}
    void HistoryStep(bool forward){
        if(sheet!=Sheet.None||recovering||!ready||web==null||web.IsDisposed)return;
        if(historyOwner==web&&unchecked(ms-historyStart)<8000)return;
        if(historySettled!=0&&unchecked(ms-historySettled)<170)return;
        if(Waiting&&!Interrupted)return;
        if(!forward&&DeckMode&&IsTikTokLive(web.CoreWebView2?.Source)){
            if(parent!=null&&!parent.IsDisposed&&IsTikTokHost(Domain(parent.CoreWebView2?.Source))&&
               !IsTikTokLive(parent.CoreWebView2.Source)){
                CancelHistory();ReturnToParent();historySettled=ms;return;
            }
            if(web.CanGoBack){
                historyOwner=web;historyStart=ms;_=BackFromTikTokLive(web);return;
            }
        }
        if(forward?web.CanGoForward:web.CanGoBack){
            historyOwner=web;historyStart=ms;
            try{if(forward)web.GoForward();else web.GoBack();}
            catch{CancelHistory();Hint(Tr("Переход недоступен","Cannot navigate"));}
            return;
        }
        if(forward)return;
        if(parent!=null){CancelHistory();ReturnToParent();return;}
        if(!DeckMode||active==null)return;
        // The start page is a real empty tab, not a panel over the old URL.
        // Reuse a blank launcher tab when returning from quick access.
        CancelHistory();ReleasePointer();
        var old=active;
        var home=!old.incognito?tabs.Find(t=>t!=old&&!t.incognito&&t.url==null):null;
        generation++;trail.Clear();Dismiss();SetEdit(false);DropCapture();
        web=null;active=null;startedView=true;Discard(old);
        if(home!=null)tabs.Remove(old);
        else{
            home=old;home.url=null;home.y=0;home.retryOnly=false;home.asleep=false;
            if(!home.key.StartsWith("tab-"))home.key="tab-"+Guid.NewGuid().ToString("N");
        }
        OpenStart(home);
    }
    async void OpenStart(Page home){
        try{
            ready=false;
            await Bounded(Switch(home),11500);
            if(IsDisposed||Expired)return;
            ready=true;ResetWatch();SaveTabs();Wake();
        }catch(Exception){if(!IsDisposed){Failure=3;Close();}}
    }
    void ReturnToParent(){
        if(parent==null)return;
        var old=web;web=parent;parent=null;
        generation++;settled=true;firstVisible=true;settleAfter=ms+80;Dismiss();SetEdit(false);
        web.Visible=true;web.BringToFront();
        address=PublicHost(web.CoreWebView2.Source)??"ViceFi";
        current=Catalog.Match(web.CoreWebView2.Source);
        status=address;success=true;Invalidate();Wake();
        Controls.Remove(old);old.Dispose();
    }
    // WebView2 owns network access. Accept only the icon of the same completed public document.
    // Never open an SVG document. Only Chromium's image decoder gets the blob,
    // never a navigation or an HTML parser. Return just a square PNG.
    const string RasterIcon=@"async function raster(blob){
        if(!blob.size||blob.size>2097152)return '';
        let url=URL.createObjectURL(blob),im=new Image(256,256);
        try{
            im.src=url;
            await Promise.race([im.decode(),new Promise((_,fail)=>setTimeout(fail,950))]);
            let w=im.naturalWidth,h=im.naturalHeight;
            if(!w||!h||w>8192||h>8192||w*h>16777216)return '';
            let c=document.createElement('canvas');c.width=c.height=256;
            let g=c.getContext('2d',{alpha:true});g.imageSmoothingQuality='high';
            let k=256/Math.max(w,h);
            g.drawImage(im,(256-w*k)/2,(256-h*k)/2,w*k,h*k);
            if(!g.getImageData(0,0,256,256).data.some((v,i)=>i%4===3&&v>32))return '';
            let quality=/image\/svg/i.test(blob.type)?8193:Math.min(w,h);
            return quality+':'+c.toDataURL('image/png').split(',')[1];
        }finally{URL.revokeObjectURL(url)}
    }";
    const string DiscoverIcon=@"(async()=>{
        "+RasterIcon+@"
        if(location.protocol!=='https:')return '';
        let list=new Map(),start=performance.now();
        function safe(raw,base){
            try{
                if(!raw||raw.length>4096)return null;
                let u=new URL(raw,base);
                if(u.protocol!=='https:'||u.port||u.username||u.password||!u.hostname.includes('.')||
                   /(^[0-9.]+$|[.]local$|[.]internal$|[.]localhost$|[.]lan$)/i.test(u.hostname))return null;
                return u.href;
            }catch{return null}
        }
        function add(raw,base,type,sizes,kind){
            let url=safe(raw,base);if(!url)return;
            let size=Math.max(0,...String(sizes||'').slice(0,160).split(/\s+/).map(s=>parseInt(s,10)||0));
            let svg=/svg/i.test(type)||/[.]svg([?#]|$)/i.test(url);
            let weight=svg?10000:kind==='apple'?8000:kind==='manifest'&&size>=128?6000:
                size>=96?4000:/png/i.test(type)||/[.]png([?#]|$)/i.test(url)?2000:0;
            let score=weight+Math.min(1024,size);
            if(!list.has(url)||list.get(url).score<score)list.set(url,{url,score,svg});
        }
        async function read(url,max){
            let a=new AbortController(),timer=setTimeout(()=>a.abort(),Math.min(1100,3600-(performance.now()-start)));
            try{
                let r=await fetch(url,{credentials:'omit',referrerPolicy:'no-referrer',redirect:'error',signal:a.signal,mode:'cors'});
                if(!r.ok||!r.body||Number(r.headers.get('content-length'))>max)return null;
                let stream=r.body.getReader(),bytes=0,chunks=[];
                for(;;){
                    let {value,done}=await stream.read();if(done)break;
                    bytes+=value.length;if(bytes>max){a.abort();return null}
                    chunks.push(value);
                }
                return new Blob(chunks,{type:r.headers.get('content-type')||''});
            }finally{clearTimeout(timer)}
        }
        let manifest;
        for(let l of [...document.querySelectorAll('link[rel][href]')].slice(0,128)){
            let rel=l.rel.toLowerCase().split(/\s+/);
            if(rel.includes('manifest'))manifest=safe(l.href,document.baseURI);
            else if(rel.some(r=>r.startsWith('apple-touch-icon')))add(l.href,document.baseURI,l.type,l.sizes,'apple');
            else if(rel.includes('icon'))add(l.href,document.baseURI,l.type,l.sizes,'icon');
        }
        if(manifest)try{
            let m=JSON.parse(await (await read(manifest,131072)).text());
            if(Array.isArray(m.icons))for(let i of m.icons.slice(0,48))
                if(i&&typeof i.src==='string')add(i.src,manifest,i.type,i.sizes,'manifest');
        }catch{}
        let best='',rank=0;
        for(let i of [...list.values()].sort((a,b)=>b.score-a.score).slice(0,5)){
            if(performance.now()-start>3300)break;
            try{
                let blob=await read(i.url,2097152);if(!blob)continue;
                if(i.svg)blob=blob.slice(0,blob.size,'image/svg+xml');
                let png=await raster(blob),size=parseInt(png,10);
                if(size>rank){rank=size;best=png}
                if(rank>=256)break;
            }catch{}
        }
        return best;
    })()";
    async Task<byte[]> CanvasIcon(CoreWebView2 view,string script,int? context,Action<int> quality=null){
        var codec=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=4194304,RecursionLimit=14};
        var args=new System.Collections.Generic.Dictionary<string,object>{
            {"expression",script},{"returnByValue",true},{"awaitPromise",true},{"silent",true}
        };
        if(context.HasValue)args["contextId"]=context.Value;
        var response=await Bounded(view.CallDevToolsProtocolMethodAsync("Runtime.evaluate",codec.Serialize(args)),5100);
        var obj=codec.Deserialize<System.Collections.Generic.Dictionary<string,System.Collections.Generic.Dictionary<string,object>>>(response);
        object value;
        if(!obj["result"].TryGetValue("value",out value))return null;
        string png=value as string;
        if(string.IsNullOrEmpty(png)||png.Length>450000)return null;
        int split=png.IndexOf(':'),size;
        if(split<1||split>4||!int.TryParse(png.Substring(0,split),out size)||size<1||size>8193)return null;
        png=png.Substring(split+1);quality?.Invoke(size);
        return await Task.Run(()=>{
            using(var bytes=new MemoryStream(Convert.FromBase64String(png),false))return Catalog.NormalizeIcon(bytes);
        });
    }
    async Task<byte[]> SiteIcon(CoreWebView2 view,Action<int> quality){
        try{
            // The isolated world shares the DOM, not the site's JS globals.
            var tree=await Bounded(view.CallDevToolsProtocolMethodAsync("Page.getFrameTree","{}"),700);
            var root=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(tree);
            var frame=(System.Collections.Generic.Dictionary<string,object>)root["frameTree"];
            string id=(string)((System.Collections.Generic.Dictionary<string,object>)frame["frame"])["id"];
            var world=await Bounded(view.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                json.Serialize(new{frameId=id,worldName="iFruitDeck.art"})),750);
            var context=json.Deserialize<System.Collections.Generic.Dictionary<string,int>>(world)["executionContextId"];
            return await CanvasIcon(view,DiscoverIcon,context,quality);
        }catch(Exception){return null;}
    }
    // Decode the original WebP bytes without a URL, a navigation, a site
    // document, or an HTMLImageElement waiting for a hidden view to paint.
    const string WebpIcon=@"async function decodeWebp(blob){
        const bitmap=await createImageBitmap(blob);
        try{
            const w=bitmap.width,h=bitmap.height;
            if(!w||!h||w>8192||h>8192||w*h>16777216)return '';
            const c=document.createElement('canvas');c.width=c.height=256;
            const g=c.getContext('2d');g.imageSmoothingQuality='high';
            const scale=256/Math.max(w,h);
            g.drawImage(bitmap,(256-w*scale)/2,(256-h*scale)/2,w*scale,h*scale);
            return Math.min(w,h)+':'+c.toDataURL('image/png').split(',')[1];
        }finally{bitmap.close()}
    }";
    async Task<byte[]> LocalIcon(FileInfo file){
        string mime;
        switch(file.Extension.ToLowerInvariant()){
            case ".svg":mime="image/svg+xml";break;
            case ".png":
                return await Task.Run(()=>{using(var input=file.OpenRead())return Catalog.NormalizeIcon(input);});
            case ".webp":mime="image/webp";break;
            case ".ico":mime="image/x-icon";break;
            case ".jpg":case ".jpeg":return await Task.Run(()=>Catalog.LoadJpeg(file));
            default:throw new NotSupportedException();
        }
        // Separate, never-navigated controller. No local paths, file bytes
        // or clipboard access in the active page or its isolated worlds.
        using(var blank=new WebView2{Visible=false,Size=new Size(256,256)}){
            Controls.Add(blank);
            try{
                await CreateView(blank,false);
                var view=blank.CoreWebView2;
                view.Settings.AreHostObjectsAllowed=false;view.Settings.IsWebMessageEnabled=false;
                view.Settings.AreDevToolsEnabled=false;
                view.NavigationStarting+=(s,e)=>e.Cancel=true;
                view.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
                view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                view.WebResourceRequested+=(s,e)=>{
                    if(!e.Request.Uri.StartsWith("blob:",StringComparison.Ordinal))
                        e.Response=engine.CreateWebResourceResponse(null,403,"Blocked","");
                };
                if(view.Source!="about:blank"&&view.Source!="")return null;
                string encoded;
                using(var input=file.OpenRead()){
                    if(input.Length<1||input.Length>2097152)return null;
                    using(var reader=new BinaryReader(input))encoded=Convert.ToBase64String(reader.ReadBytes((int)input.Length));
                }
                bool webp=mime=="image/webp";
                string decoder=webp?WebpIcon:RasterIcon;
                return await CanvasIcon(view,"(async()=>{"+decoder+
                    "const raw=Uint8Array.from(atob('"+encoded+"'),s=>s.charCodeAt(0));return "+
                    (webp?"decodeWebp":"raster")+"(new Blob([raw],{type:'"+mime+"'}))})()",null);
            }finally{if(!IsDisposed)Controls.Remove(blank);}
        }
    }
    int iconTicket;
    readonly System.Collections.Generic.Dictionary<string,Tuple<string,int,long>> iconFresh=
        new System.Collections.Generic.Dictionary<string,Tuple<string,int,long>>();
    string lastIcon;
    long nextIcon;
    async Task RefreshIcon(WebView2 owned){
        try{
            if(!DeckMode||Private||Expired||IsDisposed||paused||owned!=web||owned.IsDisposed||
                active==null||active.view!=owned||parent!=null||dialog||!success||statusCode>=400||DeviceFor(owned).inFlight)return;
            var view=owned.CoreWebView2;
            string source=view.Source,host=PublicHost(source),uri=view.FaviconUri;
            if(host==null||(uri!=null&&uri.Length>131072))return;
            string stamp=host+"\n"+uri;
            Tuple<string,int,long> fresh;
            if(iconFresh.TryGetValue(host,out fresh)&&fresh.Item1==uri&&fresh.Item2==Catalog.Epoch&&ms<fresh.Item3)return;
            if(stamp==lastIcon&&ms<nextIcon)return;
            lastIcon=stamp;nextIcon=ms+2500;
            int request=++iconTicket,epoch=Catalog.Epoch,page=generation;
            // Let the first paint and queued input go first. COM access
            // stays on the owning STA; only detached bytes go to workers.
            await Task.Delay(180);
            if(request!=iconTicket||Expired||IsDisposed||Private||generation!=page||owned!=web||
               owned.IsDisposed||view.Source!=source||view.FaviconUri!=uri||!success||paused||dialog||epoch!=Catalog.Epoch){
                if(request==iconTicket)lastIcon=null;
                return;
            }
            int quality=0;
            byte[] data=await SiteIcon(view,size=>quality=size);
            bool fallbackIcon=data==null;
            if(request!=iconTicket||Expired||IsDisposed||Private||generation!=page||owned!=web||
               owned.IsDisposed||view.Source!=source||paused||dialog||epoch!=Catalog.Epoch)return;
            if((fallbackIcon||quality<128)&&!String.IsNullOrEmpty(uri))
            try{
            using(var stream=await Bounded(view.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png),2200)){
                if(stream==null)throw new InvalidDataException();
                if(stream.CanSeek)stream.Position=0;
                using(var bytes=new MemoryStream()){
                    byte[] chunk=new byte[8192];int count;
                    while((count=stream.Read(chunk,0,chunk.Length))>0){
                        if(bytes.Length+count>2097152)throw new InvalidDataException();
                        bytes.Write(chunk,0,count);
                    }
                    bytes.Position=0;
                    var raw=bytes.GetBuffer();
                    if(bytes.Length>=24){
                        int pixels=Math.Min(raw[18]*256+raw[19],raw[22]*256+raw[23]);
                        if(data==null||pixels>quality){
                            var raster=await Task.Run(()=>Catalog.NormalizeIcon(bytes));
                            if(raster!=null){data=raster;quality=pixels;fallbackIcon=true;}
                        }
                    }
                }
            }
            }catch(Exception){/* Keep the already decoded DOM candidate. */}
            if(data==null||request!=iconTicket||Expired||IsDisposed||Private||generation!=page||owned!=web||
               owned.IsDisposed||view.Source!=source||view.FaviconUri!=uri||!success||dialog)return;
            bool changed=await Task.Run(()=>Catalog.UpdateSite(host,data,epoch,quality));
            if(Expired||IsDisposed||epoch!=Catalog.Epoch)return;
            if(iconFresh.Count>=128)iconFresh.Clear();
            if(uri==null||uri.Length<=4096)
                iconFresh[host]=Tuple.Create(uri,epoch,(long)ms+(fallbackIcon?30000:600000));
            if(!changed)return;
            Wake();
        }catch(Exception){/* Keep last valid icon. No document retries or navigation changes. */}
    }
    async Task Configure(WebView2 owned){
            var view=owned.CoreWebView2;
            BlockRequests(view);
        try{view.FaviconChanged+=(s,e)=>{_=RefreshIcon(owned);};}catch(Exception){/* Older runtime: keep cached art. */}
            view.WebResourceRequested+=(s,e)=>{
                if(e.ResourceContext!=CoreWebView2WebResourceContext.Document)return;
                var headers=e.Request.Headers;
                if(headers.Contains("Sec-Fetch-Dest")&&headers.GetHeader("Sec-Fetch-Dest")!="document")return;
                var state=DeviceFor(owned);
                if(state.pendingRequest==e.Request.Uri){
                    state.canRefresh=e.Request.Method=="GET";
                    state.pendingRequest=null;
                }
            };
            view.ProcessFailed+=(s,e)=>OnFailure(owned,e.ProcessFailedKind);
            view.Settings.AreDevToolsEnabled=false;
            view.Settings.IsWebMessageEnabled=false;
            view.Settings.AreDefaultScriptDialogsEnabled=false;
            view.ScriptDialogOpening+=(s,e)=>{if(owned==web&&sheet==Sheet.None)Hint(Tr("Диалог сайта заблокирован","Site dialog blocked"));};
            view.Settings.IsSwipeNavigationEnabled=false;
            view.Settings.AreHostObjectsAllowed=false;
            view.Settings.IsPasswordAutosaveEnabled=false;
            view.Settings.IsGeneralAutofillEnabled=false;
            view.Settings.AreDefaultContextMenusEnabled=false;
            try{
                view.ContextMenuRequested+=(s,e)=>ContextRequest(owned,e);
                view.Settings.AreDefaultContextMenusEnabled=true;
            }catch(NotImplementedException){/* No native popup on legacy runtimes. */}
            view.Settings.AreBrowserAcceleratorKeysEnabled=false;
            view.Settings.IsStatusBarEnabled=false;
            view.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
            view.DownloadStarting+=(s,e)=>e.Cancel=true;
            view.Settings.IsZoomControlEnabled=false;
            view.LaunchingExternalUriScheme+=(s,e)=>e.Cancel=true;
            view.WindowCloseRequested+=(s,e)=>{
                // Sites may dismiss a child window, not the phone's browser session.
                if(IsDisposed||paused||owned!=web||parent==null)return;
                var previous=parent;
                BeginInvoke(new Action(()=>{
                    if(!IsDisposed&&!paused&&owned==web&&parent==previous)ReturnToParent();
                }));
            };
            view.NewWindowRequested+=async(s,e)=>{
                e.Handled=true;
                if(IsExtensionPage(e.Uri))return;
                if(paused||owned!=web||fixture||dialog||sheet!=Sheet.None||!e.IsUserInitiated)return;
                if(AutomaticStore(owned,e.Uri,e.IsUserInitiated,true))return;
                if(!CanNavigate(e.Uri)){
                    Offer(e.Uri);
                    return;
                }
                if(parent!=null){
                    try{await Bounded(OpenSite(owned,e.Uri),2600);}catch(Exception){Hint(Tr("Окно не ответило","Window not responding"));}
                    return;
                }
                var hold=e.GetDeferral();WebView2 child=null;int request=generation;ulong ownerSession=session;
                try{
                    child=new WebView2{Bounds=web.Bounds,DefaultBackgroundColor=BackColor};
                    Controls.Add(child);
                    await Bounded(CreateView(child,Private),2600);
                    await Bounded(Configure(child),5400);
                    if(!await Bounded(PrepareDevice(child,e.Uri),2100)||IsDisposed||owned!=web||
                        request!=generation||session!=ownerSession||paused||Expired||sheet!=Sheet.None)return;
                    e.NewWindow=child.CoreWebView2;
                    parent=web;web=child;child=null;parent.Visible=false;web.BringToFront();settled=false;success=false;
                    SetEdit(false);Wake();
                }catch(Exception){if(!IsDisposed&&!Expired&&owned==web&&request==generation)Hint(Tr("Окно не ответило","Window not responding"));}
                finally{try{if(child!=null)child.Dispose();}finally{try{hold.Complete();}catch(Exception){}}}
            };
            var ownerState=DeviceFor(owned);
            // Same-URL reloads also begin a document; a hash change does not.
            view.ContentLoading+=(s,e)=>{
                var device=DeviceFor(owned);
                if(!device.inFlight||device.navigation!=e.NavigationId)return;
                device.browserError=e.IsErrorPage;
                device.manualStore=null;device.lastPageTap=-10000;device.ResetFeed();
                if(owned==web)ClearFeedHint();
            };
        view.HistoryChanged+=(s,e)=>{
            if(owned==web&&historyOwner==owned&&!ownerState.inFlight&&!IsDisposed&&!paused)
                HistorySettled(owned);
        };
            view.SourceChanged+=(s,e)=>{
                if(!e.IsNewDocument&&owned==web&&IsTikTokHost(Domain(view.Source)))_=ApplyTikTokStyle(owned);
                if(!e.IsNewDocument&&owned==web&&parent==null&&active!=null&&active.view==owned&&PublicHost(view.Source)!=null)
                    active.url=view.Source;
            };
            view.NavigationStarting+=(s,e)=>{
                if(IsExtensionPage(e.Uri)){e.Cancel=true;return;}
                if(dialog && !fixture){e.Cancel=true;return;}
                if(owned!=web&&owned!=parent){e.Cancel=true;return;}
                if(Catalog.QA&&!fixture)Log("navigation host="+Domain(e.Uri)+" approved="+Trusted(e.Uri));
                if(!fixture&&AutomaticStore(owned,e.Uri,e.IsUserInitiated,false)){
                    e.Cancel=true;return;
                }
                bool ok=fixture?(e.Uri=="about:blank"||e.Uri.StartsWith("data:text/html",StringComparison.Ordinal)):CanNavigate(e.Uri);
                if(!ok){
                    e.Cancel=true;
                    if(owned==web&&!fixture){blocked=true;Offer(e.Uri);}
                    return;
                }
                if(owned!=web)return;
                if(!fixture){
                    allowedHosts.Add(Domain(e.Uri));current=Catalog.Match(e.Uri);
                    var state=DeviceFor(owned);
                    state.canRefresh=false;
                    state.pendingRequest=e.Uri.Split('#')[0];
                    // History, redirects and page-owned submissions must not be replayed as GET.
                    if(DeviceChanged(state,e.Uri))_=PrepareDevice(owned,e.Uri);
                }
                BeginDocument(owned,e.NavigationId,e.Uri);bool keep=IsPanel&&sheet!=Sheet.Keys;if(!keep)trail.Clear();generation++;settled=false;success=false;firstVisible=false;blocked=false;if(!keep)Dismiss();status=Tr("Загрузка…","Loading…");
                SetEdit(false);Invalidate();Wake();
            };
            view.DOMContentLoaded+=(s,e)=>{
                _=ApplyTikTokStyle(owned);
                if(owned==web&&!IsDisposed&&ownerState.inFlight&&ownerState.navigation==e.NavigationId)_=Settle(owned,generation);};
            view.NavigationCompleted+=(s,e)=>{
                if(owned!=web||IsDisposed||!ownerState.inFlight||ownerState.navigation!=e.NavigationId||blocked&&!e.IsSuccess)return;
                ownerState.inFlight=false;
                statusCode=e.HttpStatusCode;
                var reason=e.WebErrorStatus;
                bool cancelled=!e.IsSuccess&&reason==CoreWebView2WebErrorStatus.OperationCanceled;
                bool httpPage=statusCode>=400&&statusCode<=599&&!ownerState.browserError&&!cancelled;
                success=e.IsSuccess||httpPage;
                if(success)HistorySettled(owned);else CancelHistory();
                bool offline=!e.IsSuccess&&NetworkFailure(reason,statusCode);
                if(DeckMode&&offline){
                    Log("transport failure "+reason);
                    Interrupt(Tr("Ошибка сети","Network error"),false);return;
                }
                // Do not retry a submission or override WebView's TLS, auth,
                // redirect or cancellation handling. Keep the current surface.
                if(!settled)_=Settle(owned,generation);
                address=PublicHost(view.Source)??"ViceFi";
                status=fixture?"Offline test":offline?Tr("Ошибка сети","Network error"):address;
                if(Catalog.QA)Log("complete="+e.IsSuccess+" status="+e.HttpStatusCode+" result="+e.WebErrorStatus);
                if(!cancelled)PageReady(view);
                if(e.IsSuccess&&statusCode<400)_=RefreshIcon(owned);
                if(test)Console.WriteLine("navigation "+e.IsSuccess+" HTTP "+e.HttpStatusCode+" "+e.WebErrorStatus);
                Invalidate();Wake();
            };
            // Extension errors/timeouts do not consume the page's navigation
            // budget. The first regular profile is shared by tabs and popups.
            var blocker=StartBlocker(view);
            await MobileLayout(owned,view);
            if(DeckMode&&!fixture){
                // Register once per WebView before its first navigation. Not a
                // runtime poll; other origins/child documents exit immediately.
                try{await Bounded(view.AddScriptToExecuteOnDocumentCreatedAsync(
                    "(()=>{"+TikTokOrigin+TikTokCSS(TikTokStyle)+"})()"),1100);}
                catch(Exception){Log("TikTok early style unavailable");}
            }
            if(!blocker.IsCompleted)await Task.WhenAny(blocker,Task.Delay(1350));
    }
    // Select the grapheme, not UTF-16 code units. The site receives a real
    // Backspace, retaining its input/undo handlers. Never send text off-page.
    async Task EraseElement(){
        var v=web;int epoch=generation;
        if(v==null||v.IsDisposed)return;
        try{
            await Bounded(v.CoreWebView2.ExecuteScriptAsync("(()=>{"+FieldLookup+@"
                if(!e||e.type==='password'||e.readOnly||e.disabled||!Intl.Segmenter)return;
                const segmenter=new Intl.Segmenter(undefined,{granularity:'grapheme'});
                if(typeof e.selectionStart==='number'){
                    const p=e.selectionStart;
                    if(!p||p!==e.selectionEnd)return;
                    const x=segmenter.segment(e.value).containing(p-1);
                    if(x&&x.segment.length>1)e.setSelectionRange(x.index,x.index+x.segment.length);
                }else if(e.isContentEditable){
                    const s=e.ownerDocument.getSelection();
                    if(!s||!s.isCollapsed||!s.focusNode||!e.contains(s.focusNode))return;
                    const n=s.focusNode,p=s.focusOffset;
                    if(n.nodeType===3&&p>0){
                        const x=segmenter.segment(n.data).containing(p-1);
                        if(x&&x.segment.length>1)s.setBaseAndExtent(n,x.index,n,x.index+x.segment.length);
                    }
                }
            })()"),650);
        }catch(TimeoutException){throw;}
        catch(System.Runtime.InteropServices.COMException){return;}
        if(!Expired&&!IsDisposed&&!v.IsDisposed&&web==v&&generation==epoch&&!paused)
            await Key("Backspace",8);
    }
    async Task Key(string key,int code){
        var view=web.CoreWebView2;
        string data=",\"key\":\""+key+"\",\"code\":\""+key+"\",\"windowsVirtualKeyCode\":"+code+"}";
        await Bounded(view.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"rawKeyDown\""+data),1100);
        await Bounded(view.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"keyUp\""+data),1100);
    }
    WebView2 pointerOwner;
    int dragX,dragY,downX,downY;
    bool dragged,touchDrag;
    bool IsShorts(string source){
        string host=PublicHost(source);
        return (host=="youtube.com"||host=="m.youtube.com"||host=="www.youtube.com")&&
            new Uri(source).AbsolutePath.StartsWith("/shorts/",StringComparison.Ordinal);
    }
    async Task<bool> HitSurface(WebView2 owner,int x,int y,string test){
        try{
            string js="(()=>{let u=innerWidth*"+x+"/"+W+",v=innerHeight*"+y+"/"+(H-Bar)+
                ",e=document.elementFromPoint(u,v);if(!e)return false;"+test+"})()";
            return await Bounded(owner.CoreWebView2.ExecuteScriptAsync(js),550)=="true";
        }catch(Exception){return false;}
    }
    Task<bool> PhotoSurface(WebView2 owner,int x,int y){
        return HitSurface(owner,x,y,@"if(location.hostname!=='web.telegram.org'||e.closest(
          'a,button,input,textarea,video,[role=button],[role=slider],[contenteditable=true]'))return false;
          const frame=e.closest('[class*=crop i],[class*=photo-editor i],[class*=photoEditor i],[class*=image-editor i],[class*=media-editor i],[class*=mediaEditor i],[class*=avatar-editor i],[class*=avatarEditor i]');
          if(frame)return true;
          const layer=e.closest('[role=dialog],.popup,.Modal,.modal');
          if(!layer)return false;
          return [...layer.querySelectorAll('canvas,img')].some(i=>{
              const r=i.getBoundingClientRect();
              return r.width>innerWidth*.45&&r.height>100&&u>=r.left&&u<r.right&&v>=r.top&&v<r.bottom&&
                  !!layer.querySelector('input[type=range],[class*=crop i],[class*=zoom i],[class*=resize i]');
          });");
    }
    Task<bool> ShortsSurface(WebView2 owner,int x,int y){
        return HitSurface(owner,x,y,@"if(!location.pathname.startsWith('/shorts/'))return false;
            const skip='dialog,[role=dialog],[aria-modal=true],input,textarea,[contenteditable=true],[role=slider],ytm-engagement-panel,ytm-comments-entry-point-header-renderer,ytd-engagement-panel-section-list-renderer,[class*=comments i],[class*=bottom-sheet i]';
            for(const p of [e,document.elementFromPoint(innerWidth/2,innerHeight*.28),document.elementFromPoint(innerWidth/2,innerHeight*.72)])
                if(!p||p.closest(skip))return false;
            return [...document.querySelectorAll('video')].some(i=>{
                let r=i.getBoundingClientRect();
                return r.left<=innerWidth/2&&r.right>=innerWidth/2&&r.top<innerHeight/2&&r.bottom>innerHeight/2&&
                    r.height>=innerHeight*.38&&getComputedStyle(i).visibility!=='hidden';
            });");
    }
    Task Touch(WebView2 owner,string type,params object[] contacts){
        return Bounded(owner.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent",
            json.Serialize(new{type,touchPoints=contacts})),700);
    }
    // Find the visible crop surface without requiring the pad cursor to be on it.
    async Task<Point?> PhotoWheel(WebView2 owner){
        const string js=@"(()=>{
            if(location.hostname!=='web.telegram.org')return null;
            const crop='[class*=crop i],[class*=avatar-editor i],[class*=avatarEditor i]';
            const editor='[class*=photo-editor i],[class*=photoEditor i],[class*=image-editor i],[class*=media-editor i],[class*=mediaEditor i]';
            let best=null,score=0;
            for(const e of document.querySelectorAll(crop+','+editor+',canvas,img')){
                const layer=e.closest('[role=dialog],.popup,.Modal,.modal');
                if(!e.closest(crop+','+editor)&&!(layer&&layer.querySelector(crop+',[class*=zoom i],[class*=resize i]')))continue;
                const r=e.getBoundingClientRect();
                const l=Math.max(0,r.left),t=Math.max(0,r.top),w=Math.min(innerWidth,r.right)-l,h=Math.min(innerHeight,r.bottom)-t;
                if(w<innerWidth*.32||h<80)continue;
                const x=l+w/2,y=t+h/2,node=document.elementFromPoint(x,y);
                if(!node||node.closest('button,input,textarea,video,[role=slider]')||
                   !(node.closest(crop+','+editor)||layer&&layer.contains(node)))continue;
                const rank=w*h*(e.matches(crop)?5:e.matches('canvas,img')?2:1);
                if(rank>score){best=[x/innerWidth,y/innerHeight];score=rank}
            }
            return best;
        })()";
        try{
            var xy=json.Deserialize<double[]>(await Bounded(owner.CoreWebView2.ExecuteScriptAsync(js),550));
            if(xy!=null&&xy.Length==2&&xy[0]>0&&xy[0]<1&&xy[1]>0&&xy[1]<1)
                return new Point((int)(xy[0]*W),(int)(xy[1]*(H-Bar)));
        }catch(Exception){}
        return null;
    }
    void ReleasePointer(){
        var v=pointerOwner;
        bool cancelTouch=touchDrag;touchDrag=false;
        pointerOwner=null;pointerDown=false;dragged=false;gamepad=false;
        if(v==null||v.IsDisposed)return;
        try{
            if(cancelTouch){ObserveLate(Touch(v,"touchCancel"));return;}
            var payload=json.Serialize(new{type="mouseReleased",x=dragX,y=dragY,button="left",buttons=0,clickCount=1});
            ObserveLate(Bounded(v.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",payload),1500));
        }catch(Exception){}
    }
    async Task ProcessCommand(string line){
        Wake();
        if(IsKeyTest&&(line=="fixtureBottom"||line=="measureKeys")){
            if(line=="fixtureBottom")await web.CoreWebView2.ExecuteScriptAsync("window.scrollTo(0,document.documentElement.scrollHeight);void 0");
            var metric=await web.CoreWebView2.ExecuteScriptAsync("(()=>{let f=document.getElementById('note'),r=f.getBoundingClientRect();return [innerHeight,Math.round(r.top),Math.round(r.bottom),window.seen||0,document.activeElement===f,f.value.length,f.value==='qй'];})()");
            Console.Error.WriteLine("keytest "+metric);
            return;
        }
        bool padRepeat=line.StartsWith("padRepeat "),padWheel=line.StartsWith("padWheel ");
        if(padWheel||padRepeat)line="wheel"+line.Substring(line.IndexOf(' '));
        if(await DeckCommand(line))return;
        if(dialog)return;
        if(sheet!=Sheet.None){
            if(sheet==Sheet.Album && (line=="back"||line=="forward")){Browse(line=="back"?-1:1);return;}
            var pair=line.Split(' ');int u,v;
            if(pair.Length==3&&pair[0]=="down"&&int.TryParse(pair[1],out u)&&int.TryParse(pair[2],out v))await PanelClick(u,v);
            return;
        }
        if(ChromeInput(line))return;
        if(Interrupted&&line!="back"&&line!="forward"&&line!="home"&&line!="reload")return;
        if((!settled||ms<settleAfter) && line!="back" && line!="home" && line!="reload")return;
        if(line=="menu"&&editing){sheet=Sheet.Edit;return;}
        if(line=="paste"||line=="copy"||line=="cut"||line=="selectAll"||line=="undo"||line=="redo"){await Edit(line);return;}
        if(line=="back"){Previous();return;}
        if(line=="forward"){HistoryStep(true);return;}
        if(line=="reload"){ReloadOrStop();return;}
        if(line=="home"){if(DeckMode)Panel(Sheet.Start);return;}
        if(line=="blur"){await Blur();return;}
        if(line=="tab"){await Key("Tab",9);await CheckEdit();return;}
        if(line=="enter"){await Key("Enter",13);await CheckEdit();return;}
        if(line=="caretLeft"||line=="caretRight"){
            if(!editing)return;
            bool left=line=="caretLeft";
            await Key(left?"ArrowLeft":"ArrowRight",left?37:39);
            // Flush Chromium's selection change before the next insertText.
            if(!IsDisposed)await Bounded(web.CoreWebView2.ExecuteScriptAsync("void document.activeElement?.selectionStart"),1100);
            return;
        }
        if(line=="delete"||line=="erase"||line.StartsWith("char ")){
            // The input queue can outrun both the periodic focus check and the GPU.
            // Resolve on this tab. Never interpret a failed erase as history navigation.
            var owned=web;
            int epoch=generation;
            ++checkingForInput;
            try{await CheckEdit();}finally{--checkingForInput;}
            if(!editing||paused||IsDisposed||owned!=web||epoch!=generation||sheet!=Sheet.None||dialog)return;
            if(line=="delete"){await Key("Delete",46);return;}
            if(line=="erase"){await EraseElement();return;}
            int u;
            if(int.TryParse(line.Substring(5),out u) && u>=32 && u<=65535 && u!=127){
                await Bounded(web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.insertText","{\"text\":\"\\u"+u.ToString("x4")+"\"}"),1100);
            }
            return;
        }
        var args=line.Split(' '); int x,y,delta=0;
        if(args.Length<3||!int.TryParse(args[1],out x)||!int.TryParse(args[2],out y))return;
        x=Math.Max(0,Math.Min(511,x));y=Math.Max(0,Math.Min(1023,y));
        var name=args[0];
        if((padWheel||padRepeat)&&y>=H-Bar&&(IsTikTokHost(Domain(web.CoreWebView2.Source))||IsShorts(web.CoreWebView2.Source)||PublicHost(web.CoreWebView2.Source)=="web.telegram.org")){x=W/2;y=(H-Bar)/2;}
        if(y>=H-Bar && !pointerDown){if(name=="down")Header(x);return;}
        if(name=="up"&&!pointerDown)return;
        if(name=="wheel" && (args.Length!=4||!int.TryParse(args[3],out delta)))return;
        var type=name=="down"?"mousePressed":name=="up"?"mouseReleased":name=="move"?"mouseMoved":"mouseWheel";
        if(name!="down"&&name!="up"&&name!="wheel"&&name!="move")return;
        if(name=="down"){
            if(pointerDown)ReleasePointer();
            var hitOwner=web;int hitEpoch=generation;
            bool finger=!fixture&&PublicHost(hitOwner.CoreWebView2.Source)=="web.telegram.org"&&await PhotoSurface(hitOwner,x,y);
            if(hitOwner!=web||hitEpoch!=generation||paused||Expired||IsDisposed||sheet!=Sheet.None)return;
            touchDrag=finger;
            lastGesture=ms;DeviceFor(web).lastPageTap=ms;pointerDown=true;
            pointerOwner=web;downX=x;downY=y;dragged=false;
        }
        if(pointerDown){
            if(pointerOwner!=web){ReleasePointer();return;}
            dragX=x;dragY=Math.Min(y,H-Bar-1);
            if(Math.Abs(x-downX)>4||Math.Abs(y-downY)>4)dragged=true;
        }
        if(touchDrag&&pointerDown){
            if(name=="wheel")return;
            var fingerOwner=pointerOwner;
            try{
                if(name=="up"){
                    await Touch(fingerOwner,"touchEnd");lastGesture=ms;
                    if(pointerOwner==fingerOwner){touchDrag=pointerDown=gamepad=false;pointerOwner=null;}
                }else await Touch(fingerOwner,name=="down"?"touchStart":"touchMove",
                    new{id=1,x=dragX,y=dragY,radiusX=3,radiusY=3,force=.6});
            }catch{if(pointerOwner==fingerOwner)ReleasePointer();throw;}
            return;
        }
        if(name=="up"){lastGesture=ms;pointerDown=false;pointerOwner=null;}
        if(name=="wheel" && !fixture){
            if(delta==0)return;
            var surface=web;int rev=generation;
            string document=surface.CoreWebView2.Source;
            if(!pointerDown&&(padWheel||padRepeat)&&PublicHost(document)=="web.telegram.org"){
                var center=await PhotoWheel(surface);
                if(surface!=web||generation!=rev||Expired||paused||sheet!=Sheet.None||surface.IsDisposed||surface.CoreWebView2.Source!=document)return;
                if(center.HasValue){
                    x=center.Value.X;y=center.Value.Y;
                    delta=Math.Sign(delta)*180; // one WM_MOUSEWHEEL notch after the bridge
                }
            }
            if(!pointerDown&&!editing&&IsShorts(document)&&await ShortsSurface(surface,x,y)){
                if(padRepeat||!CanSwipe(surface,rev)||!IsShorts(surface.CoreWebView2.Source))return;
                if(!padWheel&&feedEpoch==rev&&ms<feedUntil)return;
                feedEpoch=rev;feedUntil=ms+390;
                await SwipeFeed(surface,rev,Math.Sign(delta));return;
            }
            if(rev!=generation||web!=surface||paused||Expired||sheet!=Sheet.None)return;
            bool tiktok=IsTikTokHost(Domain(document));
            if(tiktok&&!pointerDown&&await StepTikTok(surface,rev,document,x,y,Math.Sign(delta),padRepeat,padWheel||padRepeat))return;
            if(!tiktok&&IsFeed&&!editing&&!IsShorts(document)){
                if(pointerDown)return;
                var owned=web;
                var epoch=generation;
                bool touch=DeviceFor(owned).mode=="mobile";
                if(!touch||await FeedSurface(owned,x,y)){
                    if(!CanSwipe(owned,epoch))return;
                    if(feedEpoch==epoch&&ms<feedUntil)return;
                    feedEpoch=epoch;feedUntil=ms+430;
                    if(touch){
                        await SwipeFeed(owned,epoch,Math.Sign(delta));return;
                    }
                    delta=Math.Sign(delta)*(int)Math.Round((H-Bar)*DeviceFor(owned).width/(double)W);
                }else if(!CanSwipe(owned,epoch))return;
            }
            delta=(int)(delta*current.scroll);
        }
        var target=web;int inputEpoch=generation;
        var payload=new System.Collections.Generic.Dictionary<string,object>{
            {"type",type},{"x",x},{"y",Math.Min(H-Bar-1,y)},{"modifiers",0},
            {"buttons",pointerDown?1:0},{"pointerType","mouse"}
        };
        if(name=="wheel"){payload["deltaX"]=0;payload["deltaY"]=delta;}
        else if(name!="move"||pointerDown){
            payload["button"]="left";
            payload["clickCount"]=name=="move"?0:1;
        }
        try{await Bounded(target.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",json.Serialize(payload)),2400);}
        catch{if(pointerOwner==target)ReleasePointer();throw;}
        if(Expired||paused||IsDisposed||target!=web||generation!=inputEpoch||sheet!=Sheet.None)return;
        if(name=="up"){
            if(fixture)Console.Error.WriteLine(await web.CoreWebView2.ExecuteScriptAsync("JSON.stringify([window.lastTest,innerWidth,scrollY,document.body.style.background])"));
            await CheckEdit();
            if(gamepad&&!dragged&&editing&&(DeckMode||IsKeyTest)&&sheet==Sheet.None)Keyboard(Field.Page);
            gamepad=false;
        }
    }
    bool IsFeed {get{return current.controls=="feed"||IsTikTokHost(address);}}
    // Narrow desktop layout: one full-width feed, with the original
    // comment controls floated as a bottom sheet rather than a second column.
    const string TikTokStyle=@"
      #ifruitdeck-menu{display:none!important}
      @media(max-width:600px){
        #ifruitdeck-menu{display:block!important;position:fixed;top:10px;left:10px;
          width:44px;z-index:2147483646;font:16px/1.3 system-ui;color:#fff;
          right:auto!important;bottom:auto!important;inset:10px auto auto 10px!important;
          overflow:visible!important;pointer-events:auto!important;max-width:none!important;
          height:auto!important;border:0!important;padding:0!important;margin:0!important;background:transparent!important}
        /* The native viewer owns the first row, including its upper-left X. */
        html[data-ifd-viewer-menu] #ifruitdeck-menu{
          inset:68px auto auto 10px!important
        }
        html[data-ifd-viewer-menu] #ifruitdeck-menu>div{
          max-height:calc(100dvh - 154px)!important
        }
        html[data-ifd-viewer-menu][data-ifd-native-nav] :is([class*=DivSideNavContainer],[data-e2e=side-nav],#side-nav){
          top:120px!important;max-height:calc(100dvh - 120px)!important
        }
        #ifruitdeck-menu::backdrop{background:transparent;pointer-events:none}
        #ifruitdeck-menu input{user-select:text!important;caret-color:white!important}
        #ifruitdeck-menu :is(button,a,input){display:block;font:inherit;color:inherit;
          border:0;border-radius:12px;padding:12px;text-align:left;background:#2c2d33;
          box-sizing:border-box;cursor:pointer;text-decoration:none;min-height:44px}
        #ifruitdeck-menu>button{width:44px;font-size:23px;padding:5px;text-align:center;background:#17171bdf}
        #ifruitdeck-menu>div{display:grid;gap:8px;width:min(290px,88vw);padding:12px;
          max-height:76dvh;overflow:auto;background:#18191ef7;border-radius:16px;margin-top:8px;
          box-shadow:0 6px 26px #0006;box-sizing:border-box}
        #ifruitdeck-menu [hidden]{display:none!important}
        #ifruitdeck-menu form{display:flex;gap:4px;margin:0}
        #ifruitdeck-menu input{min-width:0;flex:1;cursor:text}
        #ifruitdeck-menu :is(a,button):hover{background:#44464f}
        html:not([data-ifd-native-nav]) :is([data-e2e=side-nav],#side-nav,[class*=DivSideNavContainer],[class*=DivSideNavPlaceholder]){
          display:none!important
        }
        html[data-ifd-native-nav] :is([data-e2e=side-nav],#side-nav,[class*=DivSideNavContainer]){
          position:fixed!important;inset:62px auto 0 0!important;z-index:99999!important;
          max-width:90vw!important;overflow:auto!important;background:#18191e!important
        }
        :is(#main-content-homepage_hot,#main-content-homepage_follow,#column-list-container,
            #main-content-video_detail,[class*=DivMainContainer]:has(#column-list-container),
            [class*=DivContentContainer]:has(#column-list-container),[class*=DivVideoDetailContainer]:has(video),
            [class*=DivBrowserModeContainer]:has(video)){
          box-sizing:border-box!important;width:100vw!important;max-width:100vw!important;
          min-width:0!important;margin-inline:0!important;padding-inline:0!important;flex:0 0 100vw!important
        }
        :is(#column-list-container article,[id^=one-column-item-],[data-e2e=recommend-list-item-container]){
          min-width:0!important;width:100vw!important;max-width:100vw!important;
          margin-inline:0!important;padding-inline:0!important;box-sizing:border-box!important;position:relative
        }
        :is(#column-list-container,[data-e2e=recommend-list-item-container],[id^=one-column-item-],#main-content-video_detail)
          :is([class*=DivVideoWrapper],[class*=DivVideoContainer],[class*=DivPlayerContainer],
          [class*=DivVideoPlayer],[class*=DivVideoCard], [data-e2e=feed-video]),
        [data-e2e=browse-video]{
          width:100vw!important;max-width:100vw!important;min-width:0!important;flex-shrink:0!important;
          margin-inline:0!important;box-sizing:border-box!important
        }
        :is(#column-list-container,[data-e2e=recommend-list-item-container],[data-e2e=feed-video],
            [data-e2e=browse-video],#main-content-video_detail,[id^=one-column-item-]) video{
          object-fit:contain!important;width:100%!important;max-height:100dvh!important;max-width:100%!important
        }

        /* Keep the native header, dismiss button and composer in ONE sheet.
           Never fix the inner comment list independently. */
        [data-ifd-sheet],html:not(:has([data-ifd-sheet])) :is([data-e2e=comment-panel],
          [data-e2e=comment-sidebar],[class*=DivCommentPanelContainer],[class*=DivCommentSidebar],
          [class*=DivCommentSideBar],[class*=DivCommentDrawerContainer],[class*=DivCommentWindow]):not(:has(video)){
          position:fixed!important;inset:auto 0 0 0!important;transform:none!important;
          width:100vw!important;min-width:0!important;max-width:100vw!important;height:64dvh!important;
          max-height:78dvh!important;box-sizing:border-box!important;margin:0!important;
          z-index:9500!important;overflow-y:auto!important;overscroll-behavior:contain!important;
          border-radius:18px 18px 0 0!important;background:var(--ui-page-flat-1,#19191c)!important;
          box-shadow:0 -4px 20px #0004;transition:none!important
        }
        [data-ifd-sheet]{display:flex!important;flex-direction:column!important;flex:none!important}
        [data-ifd-sheet] :is([data-e2e=comment-list],[class*=DivCommentListContainer],[data-ifd-scroll]){
          min-width:0!important;width:100%!important;max-width:100%!important;box-sizing:border-box!important;
          overflow-y:auto!important;overscroll-behavior:contain!important;flex:1 1 auto!important;
          min-height:0!important;touch-action:pan-y!important
        }
        [data-ifd-sheet] [data-ifd-stack]{
          position:relative!important;inset:auto!important;transform:none!important;display:flex!important;
          flex-direction:column!important;flex:1 1 auto!important;width:100%!important;max-width:100%!important;
          min-width:0!important;min-height:0!important;height:auto!important;margin:0!important
        }
        [data-ifd-sheet] [data-ifd-scroll]{max-height:52dvh!important}
        [data-ifd-sheet] [data-ifd-close]{
          position:absolute!important;right:8px!important;top:6px!important;left:auto!important;
          bottom:auto!important;z-index:5!important;transform:none!important
        }
        [data-ifd-detail],[data-ifd-stage]{
          box-sizing:border-box!important;min-width:0!important;max-width:100vw!important;width:100vw!important;
          margin-inline:0!important;padding-inline:0!important;grid-template-columns:100%!important;
          flex-shrink:0!important;left:0!important;right:auto!important
        }
        [data-ifd-detail]{transform:none!important;contain:none!important}
        [data-ifd-stage] video{object-fit:contain!important;width:100%!important;max-height:100dvh!important}
        [data-ifd-sheet] :is([data-e2e^=comment-level],[class*=CommentText]){font-size:17px!important;line-height:1.35!important}
        /* Shell sizing must apply before hydration, including during SPA restores. */
        html[data-ifd-layout] :is(body,#root,#app,#main-content-homepage_hot,#main-content-homepage_follow,
          [class*=DivMainContainer],[class*=DivContentContainer]:has(#column-list-container),[data-ifd-feed-root]){
          min-width:0!important;max-width:100vw!important;width:100%!important;box-sizing:border-box!important;
          margin-inline:0!important;padding-inline:0!important
        }
        html[data-ifd-layout] [data-ifd-feed-root]{left:0!important;right:auto!important;translate:none!important}
        html[data-ifd-layout]:not([data-ifd-native-nav]) :is([data-e2e=nav-container],
          [class*=SideNavPlaceholder],[class*=DivSideNavWrapper],[class*=DivSideNavLayout],
          [class*=LeftSideBar],nav:has([data-e2e=nav-profile])):not(:has(video)){display:none!important}
        /* LIVE rooms and multi-guest stages have a separate desktop shell. */
        html[data-ifd-live]:not([data-ifd-native-nav]) :is([data-ifd-live-nav],[class*=LiveSideNav],[class*=SidebarContainer],
          [class*=SideBarContainer],[class*=LeftNav],[data-e2e=live-side-nav],
          [data-e2e=live-sidebar],aside:has(a[href*=""/live""])):not(:has(video)){display:none!important}
        html[data-ifd-live] :is(main,#live-room,[data-e2e=live-room],[class*=LiveRoomContainer],
          [class*=RoomLayout],[class*=LiveMain],[data-ifd-room]){
          box-sizing:border-box!important;min-width:0!important;width:100%!important;max-width:100vw!important;
          margin-inline:0!important;padding-inline:0!important;left:0!important;grid-template-columns:minmax(0,1fr)!important
        }
        html[data-ifd-live] [data-ifd-room-row]{
          display:flex!important;flex-direction:column!important;align-items:stretch!important;
          min-height:0!important;height:100dvh!important;overflow-y:auto!important
        }
        html[data-ifd-live] :is([data-e2e=live-player],[class*=LivePlayer],[class*=PlayerContainer],
          [class*=VideoArea],[class*=RoomPlayer],[data-ifd-room-player]){
          box-sizing:border-box!important;min-width:0!important;width:100%!important;max-width:100vw!important;
          min-height:0!important;margin-inline:0!important;flex-shrink:0!important
        }
        html[data-ifd-live] [data-ifd-room-player]{height:min(78dvh,177.78vw)!important}
        html[data-ifd-live] :is(video,canvas){max-width:100%!important;max-height:100%!important;object-fit:contain!important}
        html[data-ifd-live] :is([class*=GuestGrid],[class*=MultiGuest],[class*=LinkMicGrid]){
          min-width:0!important;max-width:100%!important;grid-template-columns:repeat(2,minmax(0,1fr))!important
        }
        html[data-ifd-live] :is([class*=LiveChat],[class*=ChatRoom],[data-e2e=live-chat],[data-ifd-chat]){
          width:100%!important;min-width:0!important;max-width:100vw!important;max-height:40dvh!important;
          overflow-y:auto!important;position:relative!important;inset:auto!important;flex:none!important
        }
        /* First paint uses a skeleton, not the hydrated navigation. */
        :is([class*=SkeletonSideNav],[class*=SideNavSkeleton],[data-e2e=side-nav-skeleton]){
          display:none!important
        }
        html[data-ifd-layout] :is(#column-list-container,article[data-e2e=recommend-list-item-container],
          [class*=BaseBodyContainer]:has([data-e2e=feed-video])){
          box-sizing:border-box!important;min-width:0!important;max-width:100vw!important;
          padding-inline:0!important;margin-inline:0!important;scrollbar-width:none!important
        }
        /* The native action section and video are flex siblings. Keep the
           controls in the card, but do not reserve a second column for them. */
        :is([class*=DivContentFlexLayout],article>div:has(>[data-e2e=feed-video]),[data-ifd-card]){
          position:relative!important;display:flex!important;justify-content:center!important;
          width:100%!important;max-width:100vw!important;min-width:0!important;
          padding-inline:0!important;margin-inline:0!important;box-sizing:border-box!important
        }
        :is([class*=DivContentFlexLayout],[data-ifd-card])>[data-e2e=feed-video]{
          min-width:0!important;flex:0 1 100%!important;width:100%!important;max-width:100%!important
        }
        /* Q5.8.14. A fixed side nav still had a 72px flex item in front of main.
           Remove the slot during hydration too; the opened nav is an overlay. */
        html[data-ifd-layout] :is(div,aside):has(+main):has(:is([class*=DivSideNavContainer],
          [class*=SkeletonSideNav],[class*=SideNavSkeleton],[data-e2e=side-nav],#side-nav)):not(:has(video)),
        html[data-ifd-layout] [data-ifd-nav-slot]{
          display:contents!important
        }
        html[data-ifd-layout] :is(div,aside):has(+main):has(>[class*=DivSideNavContainer]):not(:has(video)){
          min-width:0!important;flex-basis:0!important
        }
        html[data-ifd-layout] main:has(#column-list-container){
          margin-inline:0!important;padding-inline:0!important;min-width:0!important;
          width:100vw!important;flex:0 0 100vw!important;transition:none!important;translate:none!important
        }
        html[data-ifd-native-nav] :is([class*=DivSideNavContainer],[data-e2e=side-nav],#side-nav){
          position:fixed!important;inset:62px auto 0 0!important;max-height:calc(100dvh - 62px)!important;
          z-index:99999!important;transform:none!important;transition:none!important
        }
        /* The signed-in action section sits inside a zero-height dock, not
           inside the scrolling article. Offset only once from the overlay edge. */
        html:not([data-ifd-live]) :is([data-ifd-rail],[class*=SectionActionBarContainer],
          [data-e2e=feed-video]~section:has([data-e2e=like-icon])){
          position:absolute!important;inset:auto 10px 74px auto!important;z-index:32!important;
          box-sizing:border-box!important;flex:none!important;align-items:center!important;
          /* A count and a localized share caption have the same icon centre. */
          --ifd-rail-size:48px;
          width:var(--ifd-rail-size)!important;min-width:var(--ifd-rail-size)!important;
          max-width:var(--ifd-rail-size)!important;overflow:visible!important;
          margin:0!important;transform:none!important;transition:none!important;
          padding:5px 0!important;border-radius:26px!important;background:linear-gradient(#11121836,#11121863)!important;
          text-shadow:0 1px 3px #000,0 0 2px #000b!important
        }
        html:not([data-ifd-live]) [data-ifd-dock]{
          left:auto!important;right:var(--ifd-inset,2px)!important;z-index:32!important;
          transform:none!important;transition:none!important;overflow:visible!important
        }
        html:not([data-ifd-live]) [data-ifd-dock] [data-ifd-rail]{
          inset:auto 0 14px auto!important;min-width:var(--ifd-rail-size)!important
        }
        [data-ifd-rail]>:not([hidden]){align-self:center!important;margin-inline:0!important}
        [data-ifd-rail] :is([data-e2e=like-icon],[data-e2e=comment-icon],[data-e2e=favorite-icon],
            [data-e2e=share-icon],[data-e2e=repost-icon],[class*=ButtonActionItem]){
          box-sizing:border-box!important;width:var(--ifd-rail-size)!important;min-width:0!important;
          margin-inline:auto!important;align-items:center!important;text-align:center!important
        }
        [data-ifd-rail] [data-e2e=share-icon] :is(strong,[data-e2e=share-count]){
          max-width:64px!important;font-size:10px!important;line-height:14px!important;
          white-space:nowrap!important;text-align:center!important
        }
        [data-ifd-rail] :is(svg,img){filter:drop-shadow(0 1px 2px #000b)}
        [data-ifd-rail] :is(strong,[data-e2e$='-count']){text-shadow:0 1px 3px #000,0 0 2px #000c!important}
        [data-ifd-card] :is([class*=DivCreatorInfoContainer],[class*=DivMediaCardDescriptionContainer]){
          max-width:calc(100% - 62px)!important
        }
        /* In both viewers the first toolbar group is play + time, the other
           group contains label + switch. The scrub preview is NOT the clock. */
        :is([data-ifd-transport],[role=toolbar]:has(>div>button+span):has(label+div input)){
          box-sizing:border-box!important;min-width:0!important;max-width:100%!important;
          gap:6px!important;justify-content:space-between!important;flex-wrap:nowrap!important
        }
        [role=toolbar]:has(label+div input)>div:first-child:has(>button+span),
        [data-ifd-transport]>[data-ifd-time-group]{
          display:flex!important;align-items:center!important;flex:0 0 auto!important;
          width:max-content!important;min-width:max-content!important;max-width:none!important;overflow:visible!important
        }
        [role=toolbar]:has(label+div input)>div:first-child>button+span,
        [data-ifd-transport] [data-ifd-clock]{
          display:block!important;flex:none!important;white-space:nowrap!important;overflow:visible!important;
          min-width:max-content!important;width:max-content!important;max-width:none!important;text-overflow:clip!important;
          font-size:14px!important;font-variant-numeric:tabular-nums!important;text-shadow:0 1px 3px #000!important
        }
        [data-ifd-transport]>[data-ifd-tools]{
          min-width:0!important;flex:0 1 auto!important;gap:4px!important;justify-content:flex-end!important
        }
        [data-ifd-transport] [data-ifd-auto]{
          display:flex!important;flex:0 0 auto!important;min-width:0!important;width:max-content!important;
          padding-inline:3px!important;gap:0!important
        }
        [data-ifd-transport] [data-ifd-auto-label],
        [role=toolbar]:has(>div>button+span) label:has(+div input){
          display:none!important
        }
        /* A sheet has one scrolling list, not two competing vertical scrollers. */
        html [data-ifd-sheet]:has([data-ifd-scroll]){
          overflow:hidden!important;overscroll-behavior:contain!important;isolation:isolate
        }
        [data-ifd-sheet] [data-ifd-stack]:not([data-ifd-scroll]){overflow:hidden!important}
        html [data-ifd-sheet] [data-ifd-scroll]{
          overflow-y:auto!important;max-height:none!important;height:auto!important;min-height:0!important;
          flex:1 1 0%!important;scrollbar-width:thin!important;overscroll-behavior-y:contain!important
        }
        [data-ifd-sheet] [data-ifd-close]{z-index:20!important;pointer-events:auto!important}
        [data-ifd-sheet] [data-ifd-scroll]:has(:is([data-e2e^=comment-level],[class*=CommentItem]))
          :is([class*=Skeleton i],[class*=Shimmer i],[data-e2e*=skeleton i]):not(:has(button,[data-e2e^=comment-level])){
          visibility:hidden!important;animation:none!important;pointer-events:none!important
        }
        /* A zero-comment pane may never create a list. Stretch the actual
           column, not the illustration or its individual caption. */
        [data-ifd-sheet] [data-ifd-empty-path]{
          box-sizing:border-box!important;width:100%!important;max-width:100%!important;
          min-width:0!important;align-self:stretch!important;margin-inline:0!important;
          left:0!important;right:0!important;translate:none!important;transform:none!important
        }
        [data-ifd-sheet] :is([class*=Skeleton i],[class*=Shimmer i],[data-e2e*=skeleton i]),
        [data-ifd-sheet] :is([class*=Skeleton i],[class*=Shimmer i],[data-e2e*=skeleton i])::before,
        [data-ifd-sheet] :is([class*=Skeleton i],[class*=Shimmer i],[data-e2e*=skeleton i])::after{
          animation:none!important;transition:none!important
        }
        [data-ifd-sheet][data-ifd-fold]{visibility:hidden!important;pointer-events:none!important}
        [data-ifd-sheet][data-ifd-no-close]{padding-top:40px!important}
        button[data-ifd-sheet-toggle]{
          position:fixed!important;inset:calc(36dvh + 4px) 8px auto auto!important;z-index:9510!important;
          width:34px!important;height:34px!important;border-radius:50%!important;padding:0!important;
          border:0!important;color:white!important;background:#28282ddf!important;font:22px/34px system-ui!important
        }
        button[data-ifd-sheet-toggle][aria-expanded=false]{inset:auto 10px 96px auto!important}
        /* Include an empty or loading detail column. Its comment list may
           not exist yet, and a zero-comment post never creates list rows. */
        :is([class*=DivVideoDetailContainer],[class*=DivBrowserModeContainer])
          :is([class*=DivRightContainer],[data-e2e=comment-sidebar]):not(:has(video)):has(:is([contenteditable=true],[data-e2e=comment-input],[class*=CommentInput],[class*=CommentTab])){
          position:fixed!important;inset:auto 0 0 0!important;transform:none!important;
          margin:0!important;max-width:100vw!important;width:100vw!important;min-width:0!important;
          height:64dvh!important;z-index:9500!important;transition:none!important
        }
        /* LIVE: native player and public screen are sibling panes. Neither
           the min-960 shell nor its 72px navigation may shrink the video. */
        html[data-ifd-live] :is(#tiktok-live-main-container-id,#tiktok-live-main-container-id>.w-screen,
          #tiktok-live-main-container-id>.w-screen>.grow,.live-room-container,[data-e2e=live-content-container],
          [data-e2e=player-area],[data-e2e=live-room-content],[data-e2e=public-screen-container]){
          width:100%!important;min-width:0!important;max-width:100vw!important;
          box-sizing:border-box!important;margin-inline:0!important;transition:none!important
        }
        html[data-ifd-live]:not([data-ifd-native-nav]) #tiktok-live-main-container-id>.w-screen>
          :is(:has([data-e2e=nav-discover-live]),:has([data-e2e=live-side-nav-channel]),:first-child:has(+.grow)):not(:has([data-e2e=player-area])){
          display:none!important
        }
        html[data-ifd-live] :is(.live-room-container:has([data-e2e=public-screen-container]),[data-ifd-room-row]){
          display:flex!important;flex-direction:column!important;gap:0!important;padding:0!important;
          height:100dvh!important;min-height:0!important;overflow:hidden!important
        }
        html[data-ifd-live] :is([data-e2e=live-content-container],[data-ifd-room-player]){
          flex:1 1 0%!important;min-height:0!important;height:auto!important;overflow:hidden!important;padding:0!important
        }
        html[data-ifd-live] [data-e2e=live-content-container] :is([data-e2e=player-area],[data-e2e=live-room-content]){
          min-height:0!important;height:100%!important;max-height:100%!important;flex:1 1 auto!important;padding:0!important
        }
        html[data-ifd-live] :is([data-e2e=public-screen-container],[data-ifd-chat]){
          flex:0 0 32dvh!important;height:32dvh!important;max-height:32dvh!important;min-height:0!important;
          padding:0!important;inset:auto!important;position:relative!important;margin:0!important;overflow:hidden!important
        }
        html[data-ifd-live] [data-e2e=live-header-container]{padding-left:54px!important;box-sizing:border-box!important}
        html[data-ifd-live] [data-e2e=live-second-screen-container]{display:none!important}
        html[data-ifd-live] [data-e2e=live-room-content] .xgplayer>video{
          inset:0!important;transform:none!important;translate:none!important;width:100%!important;
          height:100%!important;max-width:100%!important;max-height:100%!important;object-fit:contain!important
        }
        html[data-ifd-layout],html[data-ifd-layout] body{overflow-x:clip!important;scrollbar-width:none!important}
        html[data-ifd-live] #app{width:100%!important;overflow-x:clip!important}
        html[data-ifd-live] :is([data-e2e=live-chat-container],[data-e2e=public-screen-live-chat-slot]){
          width:100%!important;min-width:0!important;min-height:0!important;max-height:100%!important
        }
        /* Q5.8.14b. Leave the native controls wired to the viewer. */
        [data-ifd-sheet][data-ifd-fold] [data-ifd-compact-actions]{
          visibility:visible!important;pointer-events:auto!important;
          position:fixed!important;inset:auto auto 90px 10px!important;
          width:max-content!important;max-width:calc(100vw - 80px)!important;
          min-width:0!important;box-sizing:border-box!important;transform:none!important;
          padding:6px 10px!important;margin:0!important;background:#101014bb!important;
          border-radius:20px!important;color:white!important;z-index:5!important
        }
        [data-ifd-sheet][data-ifd-fold] [data-ifd-compact-actions] :is(button,[role=button]){
          pointer-events:auto!important
        }
        [data-ifd-sheet][data-ifd-fold][data-ifd-grid-pane]{
          opacity:0!important;pointer-events:none!important
        }
        [data-ifd-sheet][data-ifd-fold][data-ifd-grid-pane] *{pointer-events:none!important}
        /* 512x948 room: reserve chat height BEFORE the list is measured.
           Remove the gift store and leaderboard, not the composer or messages. */
        html[data-ifd-live] [data-e2e=gift-container],
        html[data-ifd-live] [data-ifd-live-extras],
        html[data-ifd-live] [data-e2e=public-screen-container] :is(
          [data-e2e=viewer-ranking],[data-e2e=live-viewer-list],[data-e2e=audience-ranking],
          [data-e2e=live-ranking-container],[data-e2e=quick-comment-container],
          [data-e2e=quick-reply-container]):not(:has([data-e2e=chat-message],input,[contenteditable=true])){
          display:none!important
        }
        html[data-ifd-live] .live-room-container>[data-e2e=live-content-container]{
          flex:0 0 64dvh!important;height:64dvh!important;max-height:64dvh!important
        }
        html[data-ifd-live] [data-e2e=live-content-container] [data-e2e=player-area]{
          display:flex!important;flex-direction:column!important;min-height:0!important;
          height:100%!important;padding:0!important;overflow:hidden!important
        }
        html[data-ifd-live] [data-e2e=player-area] [data-e2e=live-room-content]{
          height:auto!important;flex:1 1 0%!important;min-height:0!important;width:100%!important;overflow:hidden!important
        }
        html[data-ifd-live] [data-e2e=live-room-content] .xgplayer{
          max-width:100%!important;max-height:100%!important;min-width:0!important;min-height:0!important
        }
        html[data-ifd-live] [data-e2e=live-room-content] video{
          display:block!important;max-height:100%!important;max-width:100%!important;
          width:100%!important;height:100%!important;object-fit:contain!important;object-position:center!important;
          transform:none!important;translate:none!important
        }
        html[data-ifd-live] [data-e2e=public-screen-container]{
          display:flex!important;flex-direction:column!important;min-height:0!important;
          height:36dvh!important;max-height:36dvh!important;flex:0 0 36dvh!important;
          max-width:100vw!important;overflow:hidden!important;background:#151519!important
        }
        html[data-ifd-live] [data-e2e=public-screen-container] :is([data-e2e=live-chat-container],
          [data-e2e=public-screen-live-chat-slot],[data-ifd-live-stack]){
          min-height:0!important;min-width:0!important;flex:1 1 0%!important;height:auto!important;
          display:flex!important;flex-direction:column!important;width:100%!important;max-width:100%!important
        }
        html[data-ifd-live] [data-e2e=public-screen-container] [data-ifd-live-scroll]{
          flex:1 1 0%!important;height:auto!important;min-height:0!important;max-height:100%!important;
          overflow-y:auto!important;overscroll-behavior-y:contain!important;scrollbar-width:thin!important
        }
        html[data-ifd-live] [data-e2e=live-chat-input-container]{
          box-sizing:border-box!important;flex:0 0 auto!important;max-width:100%!important;
          position:relative!important;inset:auto!important;margin:0!important
        }
        html[data-ifd-live] [data-e2e=chat-message]{
          font-size:16px!important;line-height:1.35!important;max-width:100%!important;
          overflow-wrap:anywhere!important;box-sizing:border-box!important
        }
        html[data-ifd-live] [data-e2e=chat-message] :is(span,p){
          font-size:inherit!important;line-height:inherit!important
        }
        [data-e2e=explore-category-chip]:first-child{margin-left:58px!important}
        :is([data-e2e=like-icon],[data-e2e=comment-icon],[data-e2e=share-icon],[data-e2e=favorite-icon],
            [data-e2e=like-count],[data-e2e=comment-count],[class*=DivActionItemContainer] button){
          filter:drop-shadow(0 1px 3px #000b) drop-shadow(0 0 1px #0009)
        }
        html:not([data-ifd-native-nav]):has(#column-list-container) :is(#root,[class*=DivMainContainer]):has(#column-list-container){
          margin-inline:0!important;padding-inline:0!important;min-width:0!important;max-width:100vw!important
        }
      }";
    const string TikTokLayout=@"
        const root=document.documentElement;
        if(!root||!document.body||innerWidth>600)return;
        if(!document.ifdLayout){
            const menuId='ifruitdeck-menu';
            let markers=new Map();
            const visible=n=>!!(n&&n.getClientRects().length&&n.getBoundingClientRect().width);
            const first=(q,scope=document)=>[...scope.querySelectorAll(q)].find(visible);
            const marker=(n,key)=>{
                if(!n)return;
                const attr='data-ifd-'+key;
                if(!n.hasAttribute(attr))n.setAttribute(attr,'');
                markers.set(attr,(markers.get(attr)||new Set()).add(n));
            };
            const reconcile=previous=>{
                for(const [key,nodes] of previous)for(const n of nodes){
                    if(!markers.get(key)?.has(n))n.removeAttribute(key);
                }
            };
            const listQuery='[data-e2e=comment-list],[class*=DivCommentListContainer],[class*=DivCommentListWrapper]';
            const closeQuery='[data-e2e=comment-close],[data-e2e=close-comment],[data-e2e=comment-close-icon],button[aria-label*=close i],button[aria-label*=закры i],button[aria-label*=Закры],[class*=CommentClose],[class*=CloseButton]';
            const sheetQuery='[data-e2e=comment-panel],[data-e2e=comment-sidebar],[class*=CommentPanel],[class*=CommentSideBar],[class*=CommentSidebar],[class*=CommentDrawer],[class*=CommentWindow]';
            const stageQuery='[data-e2e=browse-video],[data-e2e=feed-video],video';
            const railQuery='[class*=SectionActionBarContainer],[data-e2e=action-bar],[class*=DivActionBarContainer]';
            const switchQuery='input[type=checkbox],[role=switch],input[role=switch]';
            const transport=bar=>{
                const r=bar.getBoundingClientRect();
                if(r.width<innerWidth*.6||r.height>100||r.bottom<innerHeight*.6||r.top>innerHeight||
                    bar.closest('[data-ifd-sheet],nav,[role=menu],#ifruitdeck-menu'))return;
                const group=bar.firstElementChild;
                if(!group)return;
                const time=group.querySelector(':scope > button + span,:scope > [role=button] + span,:scope > [data-e2e=video-time]')||
                    (group.querySelector(':scope > button')&&group.querySelector(':scope > span'));
                const toggle=bar.querySelector(switchQuery+',label+div input');
                if(!time&&!toggle)return;
                marker(bar,'transport');
                if(time){marker(group,'time-group');marker(time,'clock')}
                if(!toggle)return;
                for(let n=toggle.parentElement;n&&n!==bar;n=n.parentElement){
                    const label=[...n.children].find(c=>c.matches('label')&&!c.contains(toggle)&&!c.querySelector('input,button,[role=switch]'));
                    if(!label||(time&&n.contains(time)))continue;
                    marker(n,'auto');marker(label,'auto-label');
                    let tools=n;
                    while(tools.parentElement&&tools.parentElement!==bar)tools=tools.parentElement;
                    if(tools!==group&&tools!==n)marker(tools,'tools');
                    break;
                }
            };
            const alignDock=dock=>{
                const p=dock.offsetParent;
                if(!p||!dock.isConnected)return;
                const edge=p.getBoundingClientRect().right;
                // Overlay clips at 504 in the feed; the detail stage ends at 512.
                // Do not compensate for an offscreen preload or transition.
                if(Math.abs(edge-innerWidth)>20)return;
                const inset=Math.max(0,Math.round(10+edge-innerWidth))+'px';
                if(dock.style.getPropertyValue('--ifd-inset')!==inset)dock.style.setProperty('--ifd-inset',inset);
            };
            const docks=new ResizeObserver(()=>document.querySelectorAll('[data-ifd-dock]').forEach(alignDock));
            let observed=new Set();
            const playerControls=()=>{
                const rails=new Set(document.querySelectorAll(railQuery));
                for(const video of document.querySelectorAll('[data-e2e=feed-video]')){
                    const card=video.parentElement;
                    if(!card)continue;
                    const rail=[...card.children].find(n=>n!==video&&n.querySelector('[data-e2e=like-icon]')&&
                        n.querySelector('[data-e2e=comment-icon]'));
                    if(rail){marker(card,'card');rails.add(rail)}
                }
                const next=new Set();
                for(const rail of rails){
                    if(rail.closest('[data-ifd-sheet],nav')||rail.querySelector('video'))continue;
                    const b=rail.getBoundingClientRect();
                    if(!b.width||b.width>110||b.top>innerHeight*2||b.bottom< -innerHeight)continue;
                    marker(rail,'rail');
                    // The absolute containing block is the parent in the feed
                    // and the grandparent in profile/search detail viewers.
                    const dock=rail.offsetParent;
                    if(!dock||dock===document.body||dock.offsetHeight>8||dock.offsetWidth>100||
                       getComputedStyle(dock).position!=='absolute')continue;
                    marker(dock,'dock');alignDock(dock);
                    if(dock.offsetParent)next.add(dock.offsetParent);
                }
                for(const p of observed)if(!next.has(p))docks.unobserve(p);
                for(const p of next)if(!observed.has(p))docks.observe(p);
                observed=next;
                if(document.querySelector('#column-list-container,[data-ifd-stage],[data-e2e=browse-video],[data-e2e=feed-video]')||
                   location.pathname.includes('/video/')){
                    document.querySelectorAll('[role=toolbar]').forEach(transport);
                }
            };
            // Classify locally: no user or clip identifier is sent to the host.
            const originKind=path=>/^\/(?:messages|inbox)(?:\/|$)/.test(path)?'messages':
                /^\/(?:search(?:\/|$)|@[^/]+\/?$)/.test(path)&&!path.includes('/video/')?'grid':
                path.includes('/video/')?'detail':'other';
            const priorKind=()=>{
                try{
                    const nav=window.navigation,i=nav.currentEntry.index;
                    const entry=nav.entries()[i-1];
                    if(!entry?.url)return 'other';
                    const u=new URL(entry.url);
                    return u.origin===location.origin?originKind(u.pathname):'other';
                }catch{return 'other'}
            };
            let sourceKind=originKind(location.pathname);
            if(sourceKind==='detail')sourceKind=openerKind||priorKind();
            const commentIcon='[data-e2e=comment-icon],[data-e2e=browse-comment-icon],[data-e2e=comment-button],[data-e2e=comment-count]';
            const viewDialog='dialog[open],[role=dialog],[aria-modal=true],[class*=DivVideoDetailContainer],[class*=DivBrowserModeContainer]';
            const gridDetail=pane=>{
                if(!pane||pane.matches('aside,[class*=AsideOneColumnSidebar]')||sourceKind==='messages')return false;
                const modal=pane.closest(viewDialog);
                const stage=pane.closest('[data-ifd-detail]')?.querySelector('[data-ifd-stage]');
                if(!modal&&!stage)return false;
                if(stage?.querySelector('#column-list-container'))return false;
                if(sourceKind==='grid')return true;
                // Directly opened child viewer with no accessible previous entry.
                // Do not mistake a feed sidebar or the combined inbox pane for this layout.
                return location.pathname.includes('/video/')&&!!modal&&!!stage?.querySelector(railQuery)&&
                    !pane.querySelector('[data-e2e=browse-like-icon],[data-e2e=like-icon]');
            };
            const separateActionRow=pane=>{
                // Only expose an intact compact row of native buttons. Never move
                // React elements, emulate clicks, or detach a social-share toolbar.
                const like=pane.querySelector('[data-e2e=browse-like-icon],[data-e2e=like-icon]');
                if(!like||like.closest(listQuery))return;
                for(let row=like.parentElement;row&&row!==pane;row=row.parentElement){
                    if(!row.querySelector(commentIcon))continue;
                    const b=row.getBoundingClientRect();
                    if(b.width<60||b.width>innerWidth-86||b.height<18||b.height>64||
                       row.querySelector('input,textarea,[contenteditable=true],a[href],[data-ifd-close],'+listQuery))return;
                    if(!['flex','inline-flex'].includes(getComputedStyle(row).display))return;
                    marker(row,'compact-actions');return;
                }
            };
            let fallback=null,owner=null,manual=false,requested=false,opened=false;
            const onScreen=n=>{
                const r=n.getBoundingClientRect();
                return r.width>0&&r.height>0&&r.top<innerHeight&&r.bottom>0&&r.left<innerWidth&&r.right>0&&
                       getComputedStyle(n).visibility==='visible';
            };
            const setOpen=value=>{
                if(!owner)return;
                opened=value;owner.toggleAttribute('data-ifd-fold',!value);
                if(fallback){
                    fallback.setAttribute('aria-expanded',String(value));
                    fallback.textContent=value?'×':'☵';
                }
            };
            const clearPane=()=>{
                if(owner)owner.removeAttribute('data-ifd-fold');
                fallback?.remove();fallback=owner=null;manual=opened=false;
            };
            const sheetToggle=(pane,hasClose)=>{
                const controlled=gridDetail(pane);
                if(owner&&(owner!==pane||manual!==controlled))clearPane();
                if(!pane){requested=false;return}
                const scope=pane.closest('[data-ifd-detail]')||pane.closest(viewDialog)||pane.parentElement;
                if(!controlled&&!hasClose&&(sourceKind==='messages'||pane.closest(viewDialog)))separateActionRow(pane);
                if(!controlled&&hasClose){clearPane();return}
                if(!owner){
                    owner=pane;manual=controlled;
                    setOpen(!controlled||requested);
                }
                if(controlled)marker(pane,'grid-pane');
                if(!hasClose)marker(pane,'no-close');
                const icon=controlled&&[...scope.querySelectorAll(commentIcon)].find(n=>!pane.contains(n)&&onScreen(n));
                const needButton=opened?!hasClose:!icon;
                if(!needButton){fallback?.remove();fallback=null;return}
                if(fallback?.isConnected)return;
                const btn=document.createElement('button');
                fallback=btn;btn.type='button';btn.setAttribute('data-ifd-sheet-toggle','');
                btn.addEventListener('click',ev=>{
                    ev.preventDefault();ev.stopPropagation();
                    if(manual)requested=!opened;
                    setOpen(!opened);queue();
                });
                setOpen(opened);pane.parentElement.append(btn);
            };
            // Only intercept a click on the native comment button when the site's
            // pane is already mounted but folded by us. Otherwise TikTok owns it.
            document.addEventListener('click',ev=>{
                const el=ev.target;
                if(!el.closest||el.closest('#ifruitdeck-menu,[data-ifd-sheet-toggle]'))return;
                if(el.closest('[data-ifd-close]')){requested=false;return}
                const icon=el.closest(commentIcon)||el.closest('button,[role=button]')?.querySelector(commentIcon);
                if(!icon||icon.closest('[data-ifd-sheet]'))return;
                if(manual&&owner?.isConnected&&!opened){
                    const scope=owner.closest('[data-ifd-detail]')||owner.closest(viewDialog)||owner.parentElement;
                    if(!scope.contains(icon))return;
                    ev.preventDefault();ev.stopImmediatePropagation();
                    requested=true;setOpen(true);queue();return;
                }
                requested=true;
            },true);
            const locate=()=>{
                // A background feed may remain mounted behind the opened video.
                const scope=[...document.querySelectorAll(viewDialog)].find(host=>
                    host.querySelector('video')&&[...host.querySelectorAll('video')].some(onScreen)&&
                    host.querySelector(listQuery+','+sheetQuery+',[class*=CommentInput],[data-e2e=comment-input]'))||document;
                const pick=q=>first(q,scope);
                const list=pick(listQuery)||pick('[data-e2e=comment-level-1]')?.parentElement;
                const composer=pick('[data-e2e=comment-input],[class*=CommentInput],[data-e2e=comment-post],[data-e2e=comment-text],'+
                    '[class*=Comment] [contenteditable=true],[class*=Comment] textarea,[class*=CommentTab],[class*=CommentEmpty],[class*=EmptyComment]');
                const seed=list||composer||pick(sheetQuery)||pick('[class*=AsideOneColumnSidebar]:has([class*=CommentMain]),[class*=DivRightContainer]:has([contenteditable=true])');
                if(!seed)return;
                let sheet,scroll,close,split,stage;
                for(let n=seed,j=0;n&&n!==document.body&&j<15;n=n.parentElement,j++){
                    if(!scroll&&list&&n.clientHeight>70&&n.scrollHeight>n.clientHeight+1)scroll=n;
                    const p=n.parentElement;
                    if(!p||n.id==='root'||n.id==='app'||n.matches('#column-list-container,[data-e2e=feed-video]'))break;
                    const side=[...p.children].find(c=>c!==n&&visible(c)&&(c.matches(stageQuery)||c.querySelector(stageQuery)));
                    const x=n.querySelector(closeQuery);
                    if(n.matches(sheetQuery)||n!==seed&&(x||composer&&n.contains(composer))){
                        if(!sheet||x||n.matches(sheetQuery))sheet=n;
                        if(x)close=x;
                    }
                    if(side){
                        if(!n.matches('main,article,nav')&&!n.querySelector('#column-list-container')){
                            sheet=n;split=p;stage=side;
                        }
                        break;
                    }
                    if(n.matches('article,main,[role=dialog],dialog')||n.querySelector('[data-e2e=browse-video]'))break;
                }
                if(!sheet||sheet.matches('main,article,#root,#app,body')||sheet.querySelector('[data-e2e=browse-video],#column-list-container'))return;
                marker(sheet,'sheet');marker(split,'detail');marker(stage,'stage');
                if(close&&sheet.contains(close)&&!list?.contains(close))marker(close.closest('button,[role=button]')||close,'close');
                const hasList=list&&sheet!==list&&sheet.contains(list);
                const empty=first('[class*=CommentEmpty],[class*=EmptyComment],[data-e2e=comment-empty],[data-e2e=empty-comment]',sheet);
                if(!hasList||empty||!list.querySelector('[data-e2e^=comment-level],[class*=CommentItem]')){
                    const bounds=sheet.getBoundingClientRect();
                    const anchors=[empty,hasList?list:null,composer,close,first('[class*=CommentMain]',sheet)];
                    for(const seedNode of anchors){
                        if(!seedNode||!sheet.contains(seedNode))continue;
                        for(let a=seedNode.parentElement;a&&a!==sheet&&sheet.contains(a);a=a.parentElement){
                            if(!a.matches('div,section,aside,[role=region]')||a.querySelector('video'))continue;
                            const box=a.getBoundingClientRect();
                            if(box.height>=Math.min(180,bounds.height*.5)&&box.width>0)marker(a,'empty-path');
                        }
                    }
                    // If the site supplied a plain unlabelled empty body, the
                    // tall direct child containing the header is its column.
                    for(const a of sheet.children){
                        if(!a.matches('div,section')||a.querySelector('video'))continue;
                        const b=a.getBoundingClientRect();
                        if(b.height>=bounds.height*.65&&b.width>=bounds.width*.35&&(b.width<bounds.width*.85||a.hasAttribute('data-ifd-empty-path')))
                            marker(a,'empty-path');
                    }
                }
                if(!hasList)return;
                // Keep the native list as the single scroll surface. An ancestor
                // can temporarily overflow before flex sizing has settled.
                scroll=list;
                marker(scroll,'scroll');
                for(let n=list.parentElement;n&&n!==sheet;n=n.parentElement)marker(n,'stack');
            };
            // The chat is virtualized. Resize the ancestors, never the spacer,
            // the list of translated rows or the scroll position itself.
            const chatItem='[data-e2e=chat-message]';
            const keepLive=chatItem+',[data-e2e=live-chat-input-container],[data-e2e=room-chat-input-field],input,textarea,[contenteditable=true],video,canvas';
            const liveChat=column=>{
                const chat=column.querySelector('[data-e2e=live-chat-container]');
                if(!chat)return;
                const line=chat.querySelector(chatItem);
                let scroll=chat.querySelector('[data-ifd-live-scroll]');
                for(let n=line?.parentElement;n&&n!==chat;n=n.parentElement){
                    if(/^(auto|scroll|overlay)$/.test(getComputedStyle(n).overflowY)){scroll=n;break}
                }
                if(!scroll&&!line){
                    const lists=chat.querySelectorAll('.overflow-y-scroll');
                    if(lists.length===1&&!lists[0].querySelector('input,textarea,[contenteditable=true]'))scroll=lists[0];
                }
                if(!scroll)return;
                marker(scroll,'live-scroll');
                for(let part=scroll;part&&part!==column;part=part.parentElement){
                    const p=part.parentElement;
                    if(!p||!column.contains(p))break;
                    if(p!==column)marker(p,'live-stack');
                    // The signed-in view inserts a tall audience ranking above
                    // chat and a strip of suggested reactions below it.
                    for(const sibling of p.children){
                        if(sibling===part||sibling.matches(keepLive)||sibling.querySelector(keepLive))continue;
                        const before=!!(sibling.compareDocumentPosition(part)&Node.DOCUMENT_POSITION_FOLLOWING);
                        const b=sibling.getBoundingClientRect();
                        const rank=before&&b.height>=76&&b.width>=innerWidth*.65&&
                            (sibling.querySelector('img,[role=list],a[href]')||sibling.querySelectorAll('div').length>=6);
                        const strip=!before&&b.height>=28&&b.height<=62&&b.width>=innerWidth*.6&&
                            sibling.querySelectorAll('button,[role=button],[class*=rounded-]').length>=3;
                        if(rank||strip||sibling.hasAttribute('data-ifd-live-extras'))marker(sibling,'live-extras');
                    }
                }
            };
            const layoutLive=()=>{
                const nativePlayer=first('[data-e2e=live-content-container]');
                const nativeChat=first('[data-e2e=public-screen-container]');
                if(nativePlayer&&nativeChat&&nativePlayer.parentElement===nativeChat.parentElement){
                    liveChat(nativeChat);
                    marker(nativePlayer.parentElement,'room-row');marker(nativePlayer,'room-player');marker(nativeChat,'chat');
                    return;
                }
                const player=first('[data-e2e=live-player],[class*=LivePlayerContainer],[class*=RoomPlayer]')||
                    [...document.querySelectorAll('video,canvas')].filter(visible)
                      .sort((a,b)=>b.clientWidth*b.clientHeight-a.clientWidth*a.clientHeight)[0];
                if(!player)return;
                let stage=player;
                for(let n=player.parentElement,j=0;n&&n!==document.body&&j<14;n=n.parentElement,j++){
                    if(n.matches('#app,#root'))break;
                    const chat=[...n.children].find(c=>c!==stage&&c.matches('[class*=Chat],[data-e2e=live-chat],[class*=RightContainer]'));
                    if(chat){
                        marker(n,'room-row');marker(chat,'chat');marker(stage,'room-player');
                    }
                    const nav=[...n.children].find(c=>c!==stage&&c!==chat&&
                        c.matches('nav,aside,[role=navigation],[class*=SideNav],[class*=LeftContainer]')&&
                        c.querySelector('a[href]')&&!c.querySelector('video'));
                    if(nav)marker(nav,'live-nav');
                    if(n===player.parentElement||n.matches('main,[class*=Layout],[class*=Container],[class*=Room]')||
                        n.scrollWidth>innerWidth+3||n.getBoundingClientRect().right>innerWidth+3)marker(n,'room');
                    stage=n;
                }
            };
            let retained=null;
            const placeMenu=()=>{
                const menu=document.getElementById(menuId)||retained;
                if(!menu)return;
                retained=menu;
                const host=first('dialog[open]:has(video),[role=dialog][aria-modal=true]:has(video),[class*=DivBrowserModeContainer]:has(video)')||document.body;
                // A video from a message can stay on the inbox route. Conversely,
                // the profile dialog may have a zero-height outer portal.
                const viewer=host!==document.body||location.pathname.includes('/video/')||
                    [...document.querySelectorAll('[data-e2e=browse-video],[role=dialog] video,dialog[open] video')].some(n=>{
                        const b=n.getBoundingClientRect();
                        return b.width>=innerWidth*.75&&b.height>100&&b.bottom>0&&b.top<innerHeight;
                    });
                root.toggleAttribute('data-ifd-viewer-menu',viewer&&!root.hasAttribute('data-ifd-live'));
                if(menu.parentElement!==host)host.append(menu);
                if(typeof menu.showPopover==='function'&&!menu.matches(':popover-open')){
                    try{menu.showPopover()}catch{}
                }
            };
            let viewPath=location.pathname;
            let last='',scheduled=false,timers=[],narrow=innerWidth<=600;
            const update=()=>{
                scheduled=false;
                const previous=markers;markers=new Map();
                if(innerWidth>600){sheetToggle(null,false);docks.disconnect();observed.clear();reconcile(previous);root.removeAttribute('data-ifd-layout');return}
                if(!root.hasAttribute('data-ifd-layout'))root.setAttribute('data-ifd-layout','');
                root.toggleAttribute('data-ifd-live',/^\/(?:@[^/]+\/)?live(?:\/|$)/i.test(location.pathname));
                const main=document.querySelector('main:has(#column-list-container)');
                const slot=main?.previousElementSibling;
                if(slot&&!slot.querySelector('video')&&slot.querySelector('[class*=SideNav],#side-nav,[data-e2e=side-nav]'))marker(slot,'nav-slot');
                if(root.hasAttribute('data-ifd-live')){docks.disconnect();observed.clear();layoutLive()}
                else {
                    const feed=document.getElementById('column-list-container');
                    for(let n=feed?.parentElement,j=0;n&&n!==document.body&&j<7;n=n.parentElement,j++){
                        marker(n,'feed-root');
                    }
                    locate();playerControls();
                }
                reconcile(previous);
                const pane=markers.get('data-ifd-sheet')?.values().next().value;
                const close=markers.get('data-ifd-close')?.values().next().value;
                sheetToggle(pane&&pane.getBoundingClientRect().height>0?pane:null,visible(close));
                placeMenu();
            };
            const queue=()=>{if(!scheduled){scheduled=true;requestAnimationFrame(update)}};
            const refresh=(force=false)=>{
                const route=location.pathname+location.search;
                const changed=force||route!==last;
                last=route;
                if(changed){
                    const kind=originKind(location.pathname);
                    if(kind!=='detail')sourceKind=kind;
                    if(viewPath!==location.pathname){
                        clearPane();requested=false;viewPath=location.pathname;
                    }
                    root.removeAttribute('data-ifd-native-nav');
                    const button=document.getElementById(menuId)?.firstChild;
                    if(button?.getAttribute('aria-expanded')==='true')button.click();
                    if(button)button.textContent='☰';
                    if(document.scrollingElement)document.scrollingElement.scrollLeft=0;
                }
                queue();
                timers.forEach(clearTimeout);
                timers=[90,420,1200].map(t=>setTimeout(queue,t));
                if(changed)requestAnimationFrame(()=>window.dispatchEvent(new Event('resize')));
            };
            // Only observe structural arrivals. Chat messages, timestamps and
            // style changes are not a reason to run a full layout on every frame.
            const relevant=listQuery+','+sheetQuery+',#column-list-container,dialog,[aria-modal=true],video,[data-e2e=live-player],[class*=ChatRoom],[class*=DivBrowserModeContainer],'+
              '[data-e2e=live-content-container],[data-e2e=public-screen-container],[data-e2e=live-chat-container],[data-e2e=gift-container],[data-e2e=comment-input],[class*=CommentInput],[class*=CommentEmpty],[class*=EmptyComment],[data-e2e=comment-empty],[data-e2e=empty-comment],[class*=CommentTab],[class*=CommentMain],[data-e2e=like-icon],[data-e2e=comment-icon],[data-e2e=browse-comment-icon],[data-e2e=browse-like-icon],[role=toolbar],input[type=checkbox],[role=switch],[data-e2e=comment-close],[class*=CommentClose],[class*=CloseButton],[class*=DivSideNavContainer],'+railQuery;
            const watch=new MutationObserver(records=>{
                for(const r of records){
                    for(const n of [...r.addedNodes,...r.removedNodes]){
                        if(n.nodeType!==1||n.id===menuId)continue;
                        if(root.hasAttribute('data-ifd-live')&&n.isConnected&&
                            (n.matches(chatItem)||n.firstElementChild&&n.querySelector(chatItem))&&
                            !n.closest('[data-ifd-live-scroll]')){queue();return}
                        if(n.matches(relevant)||n.firstElementChild&&n.querySelector(relevant)||
                            n.matches('[data-e2e=comment-level-1]')&&!document.querySelector('[data-ifd-sheet]')){queue();return}
                    }
                }
            });
            watch.observe(document.body,{subtree:true,childList:true});
            // Only keep the pre-LIVE scroll offset in this document. Restore it
            // on a same-document traversal or a browser cache return, not on
            // ordinary navigation, and never retry over user input.
            const livePath=p=>/^\/(?:@[^/]+\/)?live(?:\/|$)/i.test(p);
            let revisit=null,resumeId=0;
            window.navigation?.addEventListener('navigate',ev=>{
                const target=new URL(ev.destination.url);
                if(target.origin!==location.origin||!livePath(target.pathname)||livePath(location.pathname))return;
                const feed=document.getElementById('column-list-container');
                const container=feed||document.scrollingElement;
                if(container&&container.scrollTop>0)revisit={key:window.navigation.currentEntry.key,feed:!!feed,y:container.scrollTop};
                else revisit=null;
            });
            const resumePage=()=>{
                if(!revisit||livePath(location.pathname))return;
                const old=revisit;revisit=null;
                if(window.navigation?.currentEntry?.key!==old.key)return;
                const token=++resumeId;
                const attempt=()=>{
                    if(token!==resumeId||window.navigation?.currentEntry?.key!==old.key)return;
                    const n=old.feed?document.getElementById('column-list-container'):document.scrollingElement;
                    if(n&&n.clientHeight>0&&n.scrollHeight-n.clientHeight>=old.y-1){
                        if(n.scrollTop<2)n.scrollTop=old.y;
                        ++resumeId;
                    }
                };
                [80,320,800].forEach(t=>setTimeout(attempt,t));
            };
            for(const type of ['pointerdown','wheel','keydown'])window.addEventListener(type,()=>{++resumeId},{capture:true,passive:true});
            window.addEventListener('pageshow',ev=>{if(ev.persisted){refresh(true);resumePage()}});
            window.addEventListener('popstate',()=>{refresh(true);resumePage()});
            window.navigation?.addEventListener('currententrychange',()=>{refresh();resumePage()});
            window.addEventListener('resize',()=>{if(narrow!==(innerWidth<=600)){narrow=!narrow;refresh(true)}else queue()});
            document.addEventListener('scrollend',ev=>{if(ev.target.id==='column-list-container')queue()},true);
            document.addEventListener('playing',ev=>{if(ev.target.closest('[data-e2e=feed-video],[data-ifd-stage]'))queue()},true);
            document.addEventListener('click',ev=>{
                if(ev.target.closest('[data-ifd-close],[data-e2e*=comment],button[aria-label*=comment i],button[aria-label*=коммент i],a[href*=""/video/""]'))refresh();
            },true);
            document.ifdLayout={refresh,placeMenu};
        }
        document.ifdLayout.refresh();";
    const string Drawer=@"
        const id='ifruitdeck-menu';
        let menu=document.getElementById(id);
        if(menu&&menu.dataset.lang===labels[0]){
            document.ifdLayout.placeMenu();
            return;
        }
        if(menu)menu.remove();
        menu=document.createElement('div');menu.id=id;menu.dataset.lang=labels[0];
        if(typeof menu.showPopover==='function')menu.setAttribute('popover','manual');
        // Keep site video shortcuts and backdrop clicks out of our own form.
        for(const kind of ['pointerdown','pointerup','mousedown','mouseup','click','touchstart','touchend','keyup','keydown'])
            menu.addEventListener(kind,ev=>ev.stopPropagation());
        const node=(name,parent,label)=>{
            const el=document.createElement(name);parent.appendChild(el);
            if(label)el.textContent=label;
            return el;
        };
        const toggle=node('button',menu,'☰'),panel=node('div',menu);
        toggle.type='button';toggle.setAttribute('aria-label',labels[0]);
        const show=open=>{
            document.documentElement.removeAttribute('data-ifd-native-nav');
            toggle.textContent=open?'×':'☰';
            const login=panel.querySelector('a[href$=login]');
            if(open&&login){
                // Only advertise login on positive guest UI. Missing site
                // navigation on a detail page does not mean signed out.
                const accountButtons='[data-e2e=inbox-icon],[data-e2e=nav-avatar],[data-e2e=nav-profile] a[href^=""/@""],a[data-e2e=nav-profile][href^=""/@""]';
                const guest='[data-e2e=top-login-button],[data-e2e=nav-login],[data-e2e=login-button],[data-e2e=login-modal],nav a[href^=""/login""]';
                login.hidden=!!document.querySelector(accountButtons)||!document.querySelector(guest);
            }
            panel.hidden=!open;toggle.setAttribute('aria-expanded',String(open));
        };
        show(false);
        toggle.onclick=()=>show(panel.hidden&&!document.documentElement.hasAttribute('data-ifd-native-nav'));
        const form=node('form',panel),field=node('input',form);
        form.method='get';form.action='/search';field.name='q';field.type='search';
        const search=()=>{
            const q=field.value.trim();
            if(!q){field.focus({preventScroll:true});return}
            const url=new URL('/search',location.origin);
            url.searchParams.set('q',q);
            show(false);location.assign(url.href);
        };
        form.addEventListener('submit',ev=>{ev.preventDefault();ev.stopPropagation();search()});
        field.addEventListener('click',()=>field.focus({preventScroll:true}));
        field.addEventListener('keydown',ev=>{
            if(ev.key!=='Enter'||ev.isComposing)return;
            ev.preventDefault();ev.stopPropagation();search();
        });
        field.placeholder=labels[1];field.required=true;field.autocomplete='off';
        field.setAttribute('aria-label',labels[1]);node('button',form,'→').type='submit';
        for(const [text,href] of [[labels[2],'/'],[labels[3],'/following'],[labels[4],'/login']]){
            const a=node('a',panel,text);a.href=href;a.onclick=()=>show(false);
        }
        const profile=node('button',panel,labels[5]);
        profile.type='button';profile.onclick=()=>{
            show(false);
            const nav=document.querySelector('[data-e2e=side-nav],#side-nav,[class*=DivSideNavContainer]');
            const account=document.querySelector('[data-e2e=nav-profile],[data-e2e=profile-icon],[data-e2e=profile-anchor]')||
                nav?.querySelector('a[data-e2e*=profile],a[aria-label=Profile],a[aria-label=Профиль]');
            if(account){
                const link=account.closest('a[href]')||account.querySelector('a[href]');
                if(link&&link.origin===location.origin&&link.pathname.startsWith('/@')){
                    location.assign(link.href);return;
                }
            }
            if(nav){
                document.documentElement.setAttribute('data-ifd-native-nav','');
                toggle.textContent='×';
            }
            if(account)account.click();
            else if(!nav)location.assign('/login');
        };
        document.body.appendChild(menu);
        document.ifdLayout.placeMenu();
        if(!document.documentElement.hasAttribute('data-ifd-dismiss')){
            document.documentElement.setAttribute('data-ifd-dismiss','');
            document.addEventListener('pointerdown',ev=>{
                const m=document.getElementById(id);
                if(!m||m.contains(ev.target)||ev.target.closest('[data-e2e=side-nav],#side-nav,[class*=DivSideNavContainer]'))return;
                if(m.firstChild?.getAttribute('aria-expanded')==='true'||document.documentElement.hasAttribute('data-ifd-native-nav'))
                    m.firstChild.click();
            },true);
        }";
    const string TikTokOffers=@"
      [data-e2e=fyp-launch-popup],[data-e2e=middle-cta-container],
      [data-e2e=bottom-cta-container]:has([data-e2e=bottom-cta-confirm-btn]),
      [data-e2e=get-app-button],[data-e2e=download-app-banner],
      [data-e2e=app-download-banner],[data-e2e=download-app-popup],
      [data-e2e=qr-code-download],[class*=DivGetAppContainer],
      [class*=DivDownloadAppBanner]{display:none!important}";
    const string TikTokOrigin=@"if(window!==top||location.protocol!=='https:'||location.port||
        !['www.tiktok.com','m.tiktok.com','tiktok.com'].includes(location.hostname))return false;";
    string TikTokCSS(string css){
        return @"const css="+json.Serialize(css)+@";
            let style=document.adoptedStyleSheets.find(x=>x.ifruitdeckFeed===true);
            if(!style){
                style=new CSSStyleSheet();style.ifruitdeckFeed=true;
                document.adoptedStyleSheets=[...document.adoptedStyleSheets,style];
            }
            if(style.ifruitdeckText!==css){style.replaceSync(css);style.ifruitdeckText=css}
            const initShell=()=>{
                const doc=document.documentElement;
                if(!doc)return;
                doc.setAttribute('data-ifd-layout','');
                doc.toggleAttribute('data-ifd-live',/^\/(?:@[^/]+\/)?live(?:\/|$)/i.test(location.pathname));
            };
            if(document.documentElement)initShell();
            else{
                const start=new MutationObserver(()=>{
                    if(document.documentElement){start.disconnect();initShell()}
                });
                start.observe(document,{childList:true});
            }";
    }
    async Task ApplyTikTokStyle(WebView2 owner){
        try{
            if(IsDisposed||owner.IsDisposed||!DeckMode||!IsTikTokHost(Domain(owner.CoreWebView2.Source)))return;
            string css=TikTokStyle+(Catalog.prefs.closeTikTokOffer?TikTokOffers:"");
            // Child windows have an empty history. Pass only an origin category.
            string openerKind="";
            if(owner==web&&parent!=null&&!parent.IsDisposed){
                Uri page;
                string src=parent.CoreWebView2?.Source;
                if(IsTikTokHost(Domain(src))&&Uri.TryCreate(src,UriKind.Absolute,out page)){
                    if(System.Text.RegularExpressions.Regex.IsMatch(page.AbsolutePath,@"^/(?:messages|inbox)(?:/|$)"))openerKind="messages";
                    else if(System.Text.RegularExpressions.Regex.IsMatch(page.AbsolutePath,@"^/(?:search(?:/|$)|@[^/]+/?$)"))openerKind="grid";
                }
            }
            string code="(()=>{"+TikTokOrigin+@"
              if(!document.head)return;
              const openerKind="+json.Serialize(openerKind)+@";
              const labels="+json.Serialize(new[]{Tr("Меню","Menu"),Tr("Поиск","Search"),Tr("Для вас","For You"),Tr("Подписки","Following"),Tr("Войти","Log in"),Tr("Профиль","Profile")})+@";
              "+TikTokCSS(css)+TikTokLayout+@"
              "+Drawer+@"
            })()";
            await Bounded(owner.CoreWebView2.ExecuteScriptAsync(code),800);
        }catch(Exception){Log("TikTok style unavailable");}
    }
    // Let comments, dialogs, text fields and navigation consume their own
    // wheel events. A feed is identified by its route/card, never by the
    // rectangle of a video (letterboxing, ads and paused clips all differ).
    const string TikTokMotion=@"
        if(e.closest('#ifruitdeck-menu')||document.documentElement.hasAttribute('data-ifd-native-nav'))return 0;
        // Route by the actual hit target. A detail page can keep a permanent
        // comment pane open while the pointer is over the video above it.

        const visible=n=>{const r=n.getBoundingClientRect();return r.width>0&&r.height>0&&r.bottom>0&&r.top<innerHeight&&r.left<innerWidth&&r.right>0&&getComputedStyle(n).visibility==='visible'};
        const sheet=[...document.querySelectorAll('[data-ifd-sheet],[data-e2e=comment-panel],[data-e2e=comment-sidebar],[class*=DivCommentDrawerContainer]')].find(visible);
        if(sheet&&!sheet.hasAttribute('data-ifd-fold')&&sheet.contains(e)){
            const places=[];
            for(let n=e;n&&n!==sheet;n=n.parentElement)places.push(n);
            places.push(...sheet.querySelectorAll('[data-ifd-scroll],[data-e2e=comment-list],[class*=CommentList]'),sheet);
            const scroll=places.find(n=>n.clientHeight>60&&n.scrollHeight>n.clientHeight+1&&/(auto|scroll|overlay)/.test(getComputedStyle(n).overflowY));
            if(scroll){scroll.scrollTop+=dir*(pad?112:145);return 1}
            return 1;
        }
        if(editing||document.documentElement.hasAttribute('data-ifd-live'))return 0;
        const guard='#ifruitdeck-menu,nav,aside,[role=navigation],[role=menu],input,textarea,select,[role=slider],[contenteditable=true],[data-e2e*=comment],[class*=CommentList],[class*=CommentPanel],[class*=CommentContainer],[class*=CommentSidebar],[class*=CommentSideBar],[class*=CommentDrawer],[class*=BottomSheet],[data-ifd-sheet]';
        if(e.closest(guard)||document.activeElement?.matches('input,textarea,select,[contenteditable=true],[role=slider]'))return 0;
        const modal=e.closest('dialog,[role=dialog],[aria-modal=true],[class*=DivBrowserModeContainer],[class*=DivVideoDetailContainer]');
        const fullPlayer=n=>{
            if(!n||!visible(n))return false;
            const r=n.getBoundingClientRect();
            const w=Math.min(r.right,innerWidth)-Math.max(0,r.left);
            const h=Math.min(r.bottom,innerHeight)-Math.max(0,r.top);
            return w>=innerWidth*.80&&h>=innerHeight*.55;
        };
        // A 238px hover preview on a grid is not a viewer. The outer dialog
        // may itself have zero height; measure its actual stage instead.
        const stage=e.closest('[data-ifd-stage],[data-e2e=browse-video]');
        const playerIn=n=>n&&[...n.querySelectorAll('[data-ifd-stage],[data-e2e=browse-video],video')].some(fullPlayer);
        const viewer=!!(fullPlayer(stage)&&stage.querySelector('video')||playerIn(modal));
        const grid=/^\/(?:@[^/]+|search)(?:\/|$)/i.test(location.pathname)&&!location.pathname.includes('/video/');
        if(grid&&!(modal&&viewer))return 0;
        const feed=e.closest('#column-list-container,[data-e2e=feed-video],[data-e2e=recommend-list-item-container],[id^=one-column-item-]');
        const feedRoot=document.getElementById('column-list-container');
        const overlay=e.closest('[data-ifd-dock],[data-ifd-rail],[data-ifd-transport]');
        const inFeed=fullPlayer(feed)||overlay&&fullPlayer(feedRoot)||
            fullPlayer(feedRoot)&&feedRoot.parentElement?.contains(e)&&!modal;
        const detail=location.pathname.includes('/video/')&&(fullPlayer(e.closest('video'))||viewer||playerIn(e.closest('[data-ifd-detail]')));
        if(!viewer&&!inFeed&&!detail)return 0;
        if(modal&&!viewer&&!fullPlayer(feed))return 0;
        if(repeat)return 1;
        if(!pad){
            const root=document.documentElement,now=performance.now();
            const prev=Number(root.dataset.ifdLastWheel||'-999');
            const started=Number(root.dataset.ifdFirstWheel||'-999');
            root.dataset.ifdLastWheel=String(now);
            if(now-prev<180||now-started<450)return 1;
            root.dataset.ifdFirstWheel=String(now);
        }
        if(mobile)return 2;
        const buttons=dir>0?'[data-e2e=arrow-down],[data-e2e=browse-next],[data-e2e=feed-next],[data-e2e=feed-navigation-next]':
            '[data-e2e=arrow-up],[data-e2e=browse-prev],[data-e2e=feed-prev],[data-e2e=feed-navigation-prev]';
        const scope=modal||e.closest('[class*=DivBrowserModeContainer],[class*=DivVideoDetailContainer]')||document;
        for(const candidate of scope.querySelectorAll(buttons)){
            const btn=candidate.closest('button,[role=button]')||candidate;
            if(btn.disabled||btn.getAttribute('aria-disabled')==='true'||!visible(btn))continue;
            btn.click();return 1;
        }
        // Inside detail dialogs don't advance the background feed.
        // Fall through to the site's normal ArrowDown/ArrowUp handling.
        if(modal&&!modal.querySelector('#column-list-container'))return 2;
        // Virtualized feeds may use multiple nested nodes per card. Select
        // exactly one family; anchor to the current card, not the mouse tip.
        for(const selector of ['[id^=one-column-item-]','#column-list-container article','[data-e2e=recommend-list-item-container]']){
            const cards=[...scope.querySelectorAll(selector)].filter(n=>n.getClientRects().length);
            if(cards.length<2)continue;
            let index=-1,nearest=Infinity;
            const y0=innerHeight/2;
            cards.forEach((card,i)=>{
                const r=card.getBoundingClientRect();
                if(r.bottom<=0||r.top>=innerHeight)return;
                const d=Math.abs((r.top+r.bottom)/2-y0);
                if(d<nearest){nearest=d;index=i;}
            });
            if(index<0)continue;
            const target=cards[index+dir];
            if(target){
                target.scrollIntoView({block:'center',inline:'nearest',behavior:'instant'});
                return 1;
            }
            break;
        }
        return 2;";
    async Task<bool> StepTikTok(WebView2 owner,int rev,string url,int x,int y,int direction,bool repeat,bool pad){
        if(!CanSwipe(owner,rev,true)||Expired)return true;
        var state=DeviceFor(owner);
        bool mobileFeed=state.mode=="mobile";
        string script="(()=>{"+TikTokOrigin+@"
            const e=document.elementFromPoint(innerWidth*"+x+"/"+W+",innerHeight*"+y+"/"+(H-Bar)+@");
            if(!e)return 0;
            const dir="+direction+",pad="+(pad?"true":"false")+",editing="+(editing?"true":"false")+",repeat="+(repeat?"true":"false")+",mobile="+(mobileFeed?"true":"false")+";"+
            TikTokMotion+"})()";
        string action;
        try{action=await Bounded(owner.CoreWebView2.ExecuteScriptAsync(script),650);}
        catch(Exception){return true;} // a late click must not be followed by a second scroll
        if(!CanSwipe(owner,rev,true)||Expired||owner.CoreWebView2.Source!=url)return true;
        if(action!="2")return action=="1";
        if(editing)return true;
        if(mobileFeed){
            state.forwardPending=direction>0&&!Private;state.forwardAt=ms;
            await SwipeFeed(owner,rev,direction);
        }else await Key(direction>0?"ArrowDown":"ArrowUp",direction>0?40:38);
        return true;
    }
    int feedUntil,feedEpoch=-1;
    bool CanSwipe(WebView2 owned,int epoch,bool allowComments=false){
        return !IsDisposed&&!owned.IsDisposed&&owned==web&&generation==epoch&&settled&&
            !paused&&!pointerDown&&!dialog&&(allowComments||!editing)&&sheet==Sheet.None;
    }
    // Keep normal scroll inside comments, forms, site dialogs and non-video pages.
    async Task<bool> FeedSurface(WebView2 owned,int x,int y){
        string probe=@"(()=>{
            const u=Math.floor(innerWidth*"+x+@"/"+W+@"),v=Math.floor(innerHeight*"+y+@"/"+(H-Bar)+@");
            function clear(x,y){
              let start=document.elementFromPoint(x,y);
              if(!start)return false;
              for(let e=start;e;e=e.parentElement){
                if(e.matches('dialog,[role=dialog],[aria-modal=true],input,textarea,[contenteditable=true]'))return false;
                if(e!==document.body&&e!==document.documentElement&&e.scrollHeight>e.clientHeight+2&&
                    /^(auto|scroll)$/.test(getComputedStyle(e).overflowY))return false;
              }
              return true;
            }
            if(!clear(u,v)||!clear(innerWidth*.5,innerHeight*.74)||!clear(innerWidth*.5,innerHeight*.26))return false;
            return [...document.querySelectorAll('video')].some(e=>{
                let r=e.getBoundingClientRect();
                return r.left<=u&&r.right>u&&r.top<=v&&r.bottom>v&&r.height>=innerHeight*.6&&
                    r.width>=innerWidth*.6&&getComputedStyle(e).visibility!=='hidden';
            })
        })()";
        return await Bounded(owned.CoreWebView2.ExecuteScriptAsync(probe),1100)=="true";
    }
    async Task SwipeFeed(WebView2 owned,int epoch,int direction){
        var view=owned.CoreWebView2;
        bool pending=false;
        try{
            for(int i=0;i<=8;i++){
                if(!CanSwipe(owned,epoch))return;
                int y=(H-Bar)*(100+direction*(48-12*i))/200;
                string kind=i==0?"touchStart":"touchMove";
                await Bounded(view.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent",
                    json.Serialize(new{type=kind,touchPoints=new[]{new{x=W/2,y}}})),450);
                pending=true;
                if(i!=8)await Task.Delay(14);
            }
            if(!CanSwipe(owned,epoch))return;
            await Bounded(view.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent",@"{""type"":""touchEnd"",""touchPoints"":[]}"),450);
            pending=false;
        }finally{
            if(pending&&!owned.IsDisposed){
                try{await Bounded(view.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent",@"{""type"":""touchCancel"",""touchPoints"":[]}"),450);}
                catch(Exception){Log("touch target gone");}
            }
        }
    }
    async Task ReadCommands(){
        try{
            var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8,false,1024);
            while(!IsDisposed){
                var line=await input.ReadLineAsync();
                if(line==null||line=="stop"){Close();return;}
                try{await ProcessCommand(line);}catch(Exception e){if(!IsDisposed)Hint(Tr("Повторите действие","Try again"));if(fixture)Console.Error.WriteLine(e.GetType().Name);}
            }
        }catch(Exception e){Console.Error.WriteLine("iFruitDeck: channel "+e.GetType().Name);if(!IsDisposed)Close();}
    }
    async Task Preview(bool still){
        encoded.SetLength(0);encoded.Position=0;
        // An expired capture can finish late. Never give its stream to a later frame.
        var owner=web;int epoch=generation;
        var task=owner.CoreWebView2.CapturePreviewAsync(still?CoreWebView2CapturePreviewImageFormat.Png:CoreWebView2CapturePreviewImageFormat.Jpeg,encoded);
        try{await Bounded(task,900);}
        catch(TimeoutException){encoded=new MemoryStream(350000);throw;}
        if(IsDisposed||paused||owner!=web||generation!=epoch)return;
        encoded.Position=0;
        using(var doc=new Bitmap(encoded))
        using(var g=Graphics.FromImage(fallback)){
            BrowserBar(g);
            g.DrawImageUnscaled(doc,0,0);
        }
        var q=fallback.LockBits(new Rectangle(0,0,W,H),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{Marshal.Copy(q.Scan0,pixels,0,pixels.Length);}finally{fallback.UnlockBits(q);}
        fallbackFrames++;
    }
    void DrawHeader(){
        using(var g=Graphics.FromImage(fallback))BrowserBar(g);
        var q=fallback.LockBits(new Rectangle(0,H-Bar,W,Bar),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{Marshal.Copy(q.Scan0,pixels,(H-Bar)*W*4,W*Bar*4);}finally{fallback.UnlockBits(q);}
    }
    bool Valid(){
        // Reject blank / all-black surfaces on unsupported offscreen compositors.
        int n=0;
        for(int i=0;i<(H-Bar)*W*4;i+=412){if(pixels[i+3]>100 && pixels[i]+pixels[i+1]+pixels[i+2]>26 && ++n>500)return true;}
        return false;
    }
    void Report(){
        using(var bmp=new Bitmap(W,H,PixelFormat.Format32bppArgb)){
            var q=bmp.LockBits(new Rectangle(0,0,W,H),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try{Marshal.Copy(pixels,0,q.Scan0,pixels.Length);}finally{bmp.UnlockBits(q);}
            bmp.Save("phone-test.png",ImageFormat.Png);
        }
        Console.WriteLine("mobile="+mobile+" frames="+frames+" direct="+live+" preview="+fallbackFrames+" first_ms="+first+" elapsed_ms="+ms+" pixels=512x1024 host="+status+" title="+web.CoreWebView2.DocumentTitle);
        if(!success || !Valid() || frames==0 || (!fixture && statusCode!=200))Environment.ExitCode=5;
        Close();
    }
    // Offline QA, no web origin: alternate responsive, fixed and legacy widths.
    readonly int[] widths={0,423,450,500,0};
    readonly string[] zooms={"1.28","1.2","1.12","1","1.28"};
    int layoutIndex;
    void LayoutPage(){
        web.CoreWebView2.NavigateToString("<!doctype html><meta charset=utf-8>"+
            (layoutIndex%2==0?"<meta name=viewport content='width=980'>":"")+
            "<style>body{margin:0}section{height:1024px;background:#165543;width:"+
            (widths[layoutIndex]==0?"100%":widths[layoutIndex]+"px")+"}</style><section>layout</section>");
    }
    const string Measure=@"(()=>{const r=document.documentElement;return [getComputedStyle(r).zoom,innerWidth,r.scrollWidth,r.clientWidth].join('/')})()";
    double nextMediaFrame;
    // The WebView and these GDI buffers live on the same STA. A web capture
    // may be awaiting the renderer, but local controls need no web pixels.
    // Do not touch the pending stream or let two writes overlap on the QA pipe.
    void PumpChrome(){
        if(session==0||!DeckMode||ms-lastTx<80||web==null||web.IsDisposed||dialog)return;
        if(sheet==Sheet.None&&(Waiting||Interrupted||!settled)){
            using(var g=Graphics.FromImage(fallback))LoadingCard(g);
            var bits=fallback.LockBits(new Rectangle(0,0,W,H),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);}finally{fallback.UnlockBits(bits);}
        }else if(sheet!=Sheet.None&&!PageKeys)Composite();
        else return;
        var flags=(byte)((sheet==Sheet.Keys?(soft?33:1):0)|
            ((web.CanGoBack||parent!=null)?2:0)|(sheet!=Sheet.None&&!RootStart?16:0));
        if(Publish(flags)){
            if(frames==0)first=ms;
            frames++;lastTx=ms;
        }
    }
    async Task Send(){
        if(paused||!ready||IsDisposed)return;
        if(Waiting&&unchecked(ms-DeviceFor(web).due)>=0)Interrupt(Tr("Сайт не ответил","Site not responding"),true);
        if(busy){
            try{PumpChrome();}catch(Exception ex){Log("chrome "+ex.GetType().Name);}
            return;
        }
        if(test&&ms>=12000){
            if(mode=="--layout"){Environment.ExitCode=8;Close();return;}
            busy=true;
            try{
                var dims=await web.CoreWebView2.ExecuteScriptAsync("JSON.stringify([innerWidth,innerHeight,document.documentElement.scrollWidth,document.documentElement.clientWidth,devicePixelRatio])");
                Console.WriteLine("viewport="+dims);
                Console.WriteLine("media="+await web.CoreWebView2.ExecuteScriptAsync("JSON.stringify([navigator.maxTouchPoints,matchMedia('(pointer:coarse)').matches,matchMedia('(hover:none)').matches])"));
                Console.WriteLine("zoom="+await web.CoreWebView2.ExecuteScriptAsync("getComputedStyle(document.documentElement).zoom"));
                Report();
            }catch(Exception){Environment.ExitCode=6;Close();}
            return;
        }
        bool media=sheet==Sheet.None&&settled&&success&&(IsFeed||current.id=="youtube");
        bool fast=ms<busyUntil||mode=="--bench"||ms<2500||media;
        // A 15 ms timer cannot hit 31.25 ms exactly. Carry a bounded fraction
        // of a tick forward instead of adding capture time to every interval.
        double started=age.Elapsed.TotalMilliseconds;
        if(media){
            if(started<nextMediaFrame)return;
        }else{
            nextMediaFrame=0;
            if(ms-lastTx<(fast?Math.Max(16,1000/current.frameLimit):130))return;
        }
        busy=true;
        try{
            var epoch=generation;
            var startSheet=sheet;
            await TickTabs();
            if(IsDisposed||paused||epoch!=generation)return;
            bool sample=false;
            bool loading=DeckMode&&(!settled||Interrupted)&&sheet==Sheet.None;
            if(loading){
                if(ms-lastTx<75&&frames>0)return;
                using(var g=Graphics.FromImage(fallback)){
                    LoadingCard(g);
                }
                var bits=fallback.LockBits(new Rectangle(0,0,W,H),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try{Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);}finally{fallback.UnlockBits(bits);}
            // Files, Album, Approve and Link are local sheets too, despite
            // being below Sheet.Start in the enum. Only a live page needs a capture.
            }else if(sheet==Sheet.None||PageKeys){
            if(!settled || ms<settleAfter){
                if(cap!=IntPtr.Zero)NextView(cap,pixels,pixels.Length);
                if(sheet==Sheet.None)return;
            }
                if(ms>=nextCheck&&checkingForInput==0&&!pointerDown){
                    nextCheck=ms+(editing?350:900);
                    try{await CheckEdit();}catch(TimeoutException){NoteDelay();}
                }
            if(IsDisposed||paused||epoch!=generation||sheet!=Sheet.None&&!PageKeys)return;
            if(hintUntil>0&&ms>=hintUntil){hintUntil=0;Wake();}
            // Local panels are drawn in memory. Only a real document needs
            // the window surface. Consume the request once, even on failure,
            // so a missing capture backend still falls back to Preview.
            if(captureOnDocument && settled && success && !Interrupted){
                captureOnDocument=false;
                StartCapture();
            }
            if(cap!=IntPtr.Zero){
                int r=NextView(cap,pixels,pixels.Length);
                if(r==1 && Valid()){DrawHeader();sample=true;live++;forceStill=false;}
                else if(r<0 || (live==0 && ms>settleAfter+1200)){
                    DropCapture();
                }else if(!Sliding&&((!forceStill && ms-lastTx<900)||ms-lastTx<100))return;
            }
            if(!sample){
                if(!fast&&!forceStill&&!Sliding && ms-lastTx<420)return;
                await Preview(!fast);forceStill=false;
                if(IsDisposed)return;
            }
            if(IsDisposed)return;
            if(epoch!=generation || ((!settled||ms<settleAfter)&&sheet==Sheet.None))return;
            if(firstVisible && sheet==Sheet.None){
                if(Catalog.QA||test||Environment.GetEnvironmentVariable("PD_TRACE")=="1"){
                    var current=await Bounded(web.CoreWebView2.ExecuteScriptAsync(Measure),800);
                    if(IsDisposed||generation!=epoch)return;
                    Console.Error.WriteLine("iFruitDeck layout: first "+current);
                    if(mode=="--layout"){
                        await Task.Delay(350);
                        var later=await web.CoreWebView2.ExecuteScriptAsync(Measure);
                        string expected=zooms[layoutIndex];
                        var parts=later.Trim('"').Split('/');
                        bool ok=firstLayout==current&&later==current&&parts[0]==expected&&int.Parse(parts[2])<=int.Parse(parts[3])+2;
                        Console.WriteLine((ok?"PASS":"FAIL")+" width="+widths[layoutIndex]+" expected="+expected+" first="+current+" later="+later);
                        if(!ok)Environment.ExitCode=7;
                        firstVisible=false;settled=false;
                        if(++layoutIndex==widths.Length)Close();else LayoutPage();
                        return;
                    }
                }
                if(Catalog.Isolated&&web?.CoreWebView2!=null){
                    var testDevice=DeviceFor(web);
                    string dimensions=await Bounded(web.CoreWebView2.ExecuteScriptAsync("JSON.stringify([innerWidth,innerHeight,document.documentElement.clientWidth,document.documentElement.scrollWidth,Math.round(visualViewport.width),Math.round(visualViewport.height),Number(visualViewport.scale.toFixed(3)),Number(getComputedStyle(document.documentElement).zoom),navigator.maxTouchPoints,/Mobile/.test(navigator.userAgent)])"),800);
                    if(IsDisposed||generation!=epoch)return;
                    if(System.Text.RegularExpressions.Regex.IsMatch(dimensions??"","^[0-9.,truefalsnull\\[\\] \"-]{5,140}$"))
                        Console.Error.WriteLine("IFD-Q5: layout "+testDevice.mode+" HTTP "+statusCode+" "+dimensions);
                }
                firstVisible=false;
            }
            }
            if(IsDisposed||paused||generation!=epoch||sheet!=startSheet)return;
            if(frames==0)first=ms;
            frames++; lastTx=ms;
            if(media){
                double interval=1000d/current.frameLimit;
                nextMediaFrame=nextMediaFrame==0?started+interval:
                    Math.Max(nextMediaFrame,started-Math.Min(15,interval*.45))+interval;
            }
            if(test){if(sheet!=Sheet.None)Composite();return;}
            Composite();
            lead[3]=(byte)((sheet==Sheet.Keys?(soft?33:1):editing&&sheet==Sheet.None?1:0)|((web.CanGoBack||parent!=null)?2:0)|(sample?4:0)|(success?8:0)|(sheet!=Sheet.None&&!RootStart?16:0));
            if(session!=0){Publish(lead[3]);return;}
            await Task.Run(()=>{stream.Write(lead,0,4);stream.Write(pixels,0,pixels.Length);stream.Flush();});
        }catch(TimeoutException){
            Log("frame wait expired");forceStill=true;
        }catch(IOException){Close();}
        catch(Exception e){
            if(Catalog.QA)Log("paint error "+e.GetType().Name);
            DropCapture();
            if(frames==0 && ms>8000){Console.Error.WriteLine("iFruitDeck: frame "+e.GetType().Name);if(session!=0)Failure=4;else Environment.ExitCode=4;Close();}
        }finally{busy=false;}
    }
}
