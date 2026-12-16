using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Drawing;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

internal sealed partial class Phone {
    sealed class Page {
        internal string key,url;
        internal int y;
        internal WebView2 view;
        internal bool asleep,incognito;
        internal int stamp;
        internal bool retryOnly;
        internal string retryLink;
    }
    readonly List<Page> tabs=new List<Page>();
    Page active;
    int serial, nextSave;
    bool started;
    DeckSite current=Catalog.Browser;
    CoreWebView2Environment engine;
    bool extensionApi,blockerStarted,blockerReady,blockerBusy,blockerError;
    int blockerTicket;
    string BlockerLabel(){
        if(blockerBusy)return "…";
        if(blockerError)return Tr("Ошибка","Error");
        if(!Catalog.prefs.block)return Tr("Выкл","Off");
        return blockerReady?"uBOL":Tr("Резерв","Fallback");
    }
    static bool IsExtensionPage(string uri){
        return uri!=null&&(uri.StartsWith("chrome-extension:",StringComparison.OrdinalIgnoreCase)||
            uri.StartsWith("extension:",StringComparison.OrdinalIgnoreCase));
    }
    Task StartBlocker(CoreWebView2 view){
        if(!extensionApi||blockerStarted||!DeckMode||Catalog.Isolated||Catalog.QA)return Task.CompletedTask;
        try{
            if(view.Profile.IsInPrivateModeEnabled)return Task.CompletedTask;
            blockerStarted=true;
            return ApplyBlocker(view.Profile,false);
        }catch(Exception){return Task.CompletedTask;}
    }
    static string LiteFolder(out string version){
        version=null;
        string root=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Phone).Assembly.Location),"..","extensions"));
        string path=Path.Combine(root,"ublock-lite");
        var file=new FileInfo(Path.Combine(path,"manifest.json"));
        if(!file.Exists||file.Length>524288||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||
           new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint)||
           new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        var codec=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=524288,RecursionLimit=24};
        var m=codec.Deserialize<Dictionary<string,object>>(File.ReadAllText(file.FullName));
        if(!Equals(m["manifest_version"],3)||!File.Exists(Path.Combine(path,"js","background.js"))||
            !File.Exists(Path.Combine(path,"js","mode-manager.js"))||
            !File.Exists(Path.Combine(path,"rulesets","main","ublock-filters.json")))return null;
        version=m["version"] as string;
        if(String.IsNullOrEmpty(version)||version.Length>40)return null;
        return path;
    }
    async Task ApplyBlocker(CoreWebView2Profile profile,bool explicitToggle){
        int request=++blockerTicket;
        bool enable=Catalog.prefs.block;
        blockerBusy=true;blockerError=false;blockerReady=false;
        try{
            if(!extensionApi||profile.IsInPrivateModeEnabled)return;
            var prefs=Catalog.prefs;
            var installed=await Bounded(profile.GetBrowserExtensionsAsync(),1000);
            if(IsDisposed||request!=blockerTicket)return;
            var item=installed.FirstOrDefault(e=>e.Id==prefs.liteId);
            if(!enable){
                if(item!=null&&item.IsEnabled)await Bounded(item.EnableAsync(false),1500);
                return;
            }
            string version;
            var folder=LiteFolder(out version);
            if(folder==null){
                if(item!=null&&item.IsEnabled)await Bounded(item.EnableAsync(false),1200);
                return;
            }
            if(item!=null&&!item.IsEnabled&&!explicitToggle&&prefs.liteVersion==version)return;
            // WebView2 persists registration. Re-adding on every new tab
            // resets content scripts; only add after removal or replacement.
            if(item==null||prefs.liteVersion!=version){
                var previous=item;
                var pending=profile.AddBrowserExtensionAsync(folder);
                try{item=await Bounded(pending,3700);}
                catch(TimeoutException){
                    ObserveLate(FinishDelayedAdd(pending,request,version));
                    return;
                }
                if(request!=blockerTicket||IsDisposed)return;
                if(item==null)return;
                if(previous!=null&&previous.Id!=item.Id)
                    await Bounded(previous.EnableAsync(false),900);
                RememberBlocker(item,version);
            }
            if(!item.IsEnabled&&explicitToggle)await Bounded(item.EnableAsync(true),1500);
            if(request==blockerTicket)blockerReady=item.IsEnabled;
        }catch(Exception e){
            if(request==blockerTicket)blockerError=!enable;
            Log("uBOL unavailable: "+e.GetType().Name);
        }finally{
            if(request==blockerTicket&&!IsDisposed){blockerBusy=false;Wake();}
        }
    }
    void RememberBlocker(CoreWebView2BrowserExtension item,string version){
        Catalog.prefs.liteId=item.Id;Catalog.prefs.liteVersion=version;
        Catalog.Save();
    }
    async Task FinishDelayedAdd(Task<CoreWebView2BrowserExtension> pending,int request,string version){
        var item=await pending;
        if(item==null||IsDisposed)return;
        if(!Catalog.prefs.block){
            if(item.IsEnabled)await Bounded(item.EnableAsync(false),1200);
            return;
        }
        if(request!=blockerTicket)return;
        RememberBlocker(item,version);blockerReady=item.IsEnabled;Wake();
    }
    async Task ToggleBlocker(){
        if(blockerBusy||Private||dialog)return;
        var p=Catalog.prefs;
        p.block=!p.block;
        if(!Catalog.Save()){p.block=!p.block;Hint(Tr("Не удалось сохранить выбор","Could not save your choice"));return;}
        Wake();
        try{
            if(extensionApi)await ApplyBlocker(web.CoreWebView2.Profile,true);
            else blockerError=blockerReady=false;
        }
        catch(Exception){blockerReady=false;blockerError=!p.block;}
        if(IsDisposed||paused||sheet!=Sheet.Options)return;
        if(blockerError)Hint(Tr("Не удалось отключить uBOL","Could not disable uBOL"));
        else if(p.block&&!blockerReady)Hint(Tr("uBOL недоступен. Базовый фильтр","uBOL unavailable. Local filter only"));
        else Hint(Tr("Обновите открытые страницы","Reload open pages"));
    }
    bool DeckMode {get{return !test&&!fixture;}}
    static void Log(string evt){if(Catalog.QA)Console.Error.WriteLine("Deck: "+evt);}
    bool captureOnDocument;
    void StartCapture(){
        if(cap!=IntPtr.Zero||Environment.GetEnvironmentVariable("PD_PREVIEW_ONLY")=="1")return;
        try{cap=BeginView(Handle);}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
    }
    // A cold UI replacement in this process can recover a non-private tab.
    // The full address is never serialized into settings.json.
    sealed class WarmState {
        internal Saved[] pages;
        internal string last;
        internal HashSet<string> interrupted;
    }
    static volatile WarmState warm;
    void RememberSession(){
        if(!DeckMode||Expired||IsDisposed)return;
        if(!Catalog.prefs.multi){warm=null;return;}
        if(Private)return;
        var chosen=active!=null&&!active.incognito?active:null;
        warm=new WarmState{
            last=chosen?.key,
            interrupted=new HashSet<string>(tabs.Where(t=>!t.incognito&&t.retryOnly).Select(t=>t.key)),
            pages=tabs.Where(t=>!t.incognito&&(t.url==null||PublicHost(t.url)!=null))
                 .Take(12).Select(t=>new Saved{id=t.key,url=t.url,y=t.y}).ToArray()
        };
    }
    void SaveTabs(){
        if(!DeckMode||Private)return;
        RememberSession();
        var p=Catalog.prefs;
        p.tabs.Clear();p.active=null;
        if(p.restore){
            foreach(var t in tabs.Take(12)){
                if(t.incognito)continue;
                string u=CleanLink(t.url);
                if(u==null)continue;
                p.tabs.Add(new Saved{id=t.key,url=u,y=t.y});
            }
            p.active=active!=null&&!active.incognito?active.key:null;
        }
        Catalog.Save();
    }
    async Task ReadPosition(){
        var t=active;
        if(!DeckMode||t==null||t.view==null||t.view!=web||parent!=null)return;
        try{
            var c=t.view.CoreWebView2;
            if(PublicHost(c.Source)==null||!success)return;
            t.url=c.Source;int y;
            if(int.TryParse(await Bounded(c.ExecuteScriptAsync("Math.round(window.scrollY)"),600),out y))t.y=Math.Max(0,Math.Min(10000000,y));
        }catch(Exception){}
    }
    void Discard(Page t){
        if(t?.view==null)return;
        var old=t.view;t.view=null;
        Controls.Remove(old);old.Dispose();
    }
    async Task SleepTab(){
        var t=active;
        if(t==null||t.view==null)return;
        await ReadPosition();
        var v=t.view;
        try{
            // Do not retain an uncommitted, stopped or failed renderer.
            if(DeckMode&&(DeviceFor(v).inFlight||DeviceFor(v).issue!=null)){
                v.CoreWebView2.Stop();Discard(t);return;
            }
            v.CoreWebView2.IsMuted=true;
            await Bounded(v.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('video,audio').forEach(m=>m.pause());void 0"),620);
            v.Visible=false;
            bool slept=await Bounded(v.CoreWebView2.TrySuspendAsync(),700);
            Log("suspend="+slept);
            if(t.incognito||!slept||Catalog.prefs.memory==0||!Catalog.prefs.multi){Discard(t);return;}
            t.asleep=true;
            if(Catalog.prefs.memory==1)Expire(t,t.stamp);
        }catch(Exception){Discard(t);}
    }
    async void Expire(Page t,int stamp){
        await Task.Delay(TimeSpan.FromMinutes(5));
        if(!IsDisposed&&t.asleep&&t.stamp==stamp&&Catalog.prefs.memory==1)Discard(t);
    }
    Task StartDeck(){return Switch(StartPage());}
    Page StartPage(){
        var target=Catalog.Selected();
        var local=Catalog.prefs.multi?warm:null;
        if(!started){
            started=true;
            if(local!=null){
                foreach(var saved in local.pages){
                    if(!saved.id.StartsWith("tab-")&&Catalog.ById(saved.id)==null)continue;
                    tabs.Add(new Page{key=saved.id,url=saved.url,y=saved.y,retryOnly=local.interrupted.Contains(saved.id)});
                }
            }else if(Catalog.prefs.restore){
                foreach(var saved in Catalog.prefs.tabs){
                    if(!saved.id.StartsWith("tab-")&&Catalog.ById(saved.id)==null)continue;
                    if(!tabs.Any(t=>t.key==saved.id))tabs.Add(new Page{key=saved.id,url=CleanLink(saved.url),y=Math.Max(0,Math.Min(10000000,saved.y))});
                }
            }
        }
        Page dest;
        // Never restore a private page by reopening the public phone icon.
        if(rescueHome){
            rescueHome=false;
            return tabs.FirstOrDefault(t=>!t.incognito&&t.url==null)??(tabs.Count<12?NewPage():new Page{key="tab-"+Guid.NewGuid().ToString("N")});
        }
        if(target==Catalog.Browser){
            var last=local!=null?local.last:Catalog.prefs.restore?Catalog.prefs.active:null;
            dest=Catalog.prefs.multi?tabs.FirstOrDefault(t=>!t.incognito&&t.key==last):null;
            if(dest==null)dest=tabs.FirstOrDefault(t=>!t.incognito&&t.key.StartsWith("tab-"));
            if(dest==null)dest=NewPage();
        }else{
            dest=tabs.FirstOrDefault(t=>t.key==target.id);
            if(dest==null)dest=NewPage(target);
        }
        return dest;
    }
    bool Private {get{return active!=null&&active.incognito;}}
    CoreWebView2ControllerOptions PrivateControllers(bool incognito){
        var opt=engine.CreateCoreWebView2ControllerOptions();
        opt.ProfileName=incognito?"DeckPrivate":"QA";
        opt.IsInPrivateModeEnabled=true;
        return opt;
    }
    Task CreateView(WebView2 target,bool incognito){
        return Bounded(!incognito&&!Catalog.Isolated?
            target.EnsureCoreWebView2Async(engine):
            target.EnsureCoreWebView2Async(engine,PrivateControllers(incognito)),5500);
    }
    Page NewPage(DeckSite profile=null,bool incognito=false){
        if(tabs.Count>=12){var tail=tabs.Last();Discard(tail);tabs.Remove(tail);}
        var tab=new Page{incognito=incognito,key=profile?.id??"tab-"+Guid.NewGuid().ToString("N"),url=profile?.url};
        tabs.Add(tab);return tab;
    }
    // Switch() moves the active page to the front of the recents list.
    // Keep the starting order for the duration of a shoulder-button cycle.
    Page[] cycle;
    async Task CycleTab(int direction){
        if(!Catalog.prefs.multi||active==null||Private)return;
        if(cycle==null||cycle.Length!=tabs.Count||cycle.Any(t=>t.incognito||!tabs.Contains(t)))
            cycle=tabs.Where(t=>!t.incognito).ToArray();
        int i=Array.IndexOf(cycle,active);
        if(i<0||cycle.Length<2)return;
        await Switch(cycle[(i+direction+cycle.Length)%cycle.Length],true);
    }
    async Task Switch(Page dest,bool cycling=false){
        if(dest==null)return;
        CancelHistory();ReleasePointer();
        if(!cycling)cycle=null;
        if(parent!=null)ReturnToParent();
        trail.Clear();generation++;settled=false;firstVisible=false;Dismiss();SetEdit(false);DropCapture();
        int switchToken=generation;
        if(active!=null&&active!=dest&&!active.asleep&&active.view!=null)await SleepTab();
        if(IsDisposed||Expired||generation!=switchToken)return;
        if(active!=dest&&active!=null&&active.incognito){tabs.Remove(active);Discard(active);}
        var spare=active==null&&!startedView?web:null;startedView=true;
        active=dest;tabs.Remove(dest);tabs.Insert(0,dest);
        dest.stamp=++serial;
        if(!Catalog.prefs.multi)foreach(var other in tabs.Skip(1).ToArray()){Discard(other);tabs.Remove(other);}
        foreach(var old in tabs.Skip(ViewLimit()))Discard(old);
        allowedHosts.Clear();
        var site=Catalog.ById(dest.key);
        string url=dest.url??site?.url;
        current=Catalog.Match(url);
        string host=Domain(url);
        if(host!="")allowedHosts.Add(host);
        bool resume=dest.view!=null;
        if(!resume){
            web=spare??new WebView2{Bounds=new Rectangle(0,0,W,H-Bar),DefaultBackgroundColor=BackColor};
            if(spare==null){
                Controls.Add(web);
                var fresh=web;
                await CreateView(fresh,dest.incognito);
                if(Expired||IsDisposed||fresh!=web||generation!=switchToken)return;
                await Bounded(Configure(fresh),5400);
                if(Expired||IsDisposed||fresh!=web||generation!=switchToken)return;
            }
            dest.view=web;
        }else web=dest.view;
        if(dest.asleep&&web.CoreWebView2.IsSuspended)web.CoreWebView2.Resume();
        dest.asleep=false;
        mobile=DeviceFor(web).mode!="desktop";
        web.Visible=true;web.BringToFront();web.CoreWebView2.IsMuted=false;
        address=host==""?"ViceFi":host;success=false;
        captureOnDocument=string.IsNullOrEmpty(url);
        if(!captureOnDocument)StartCapture();
        Wake();
        if(dest.retryOnly&&url!=null){
            var d=DeviceFor(web);d.inFlight=false;d.retryUrl=dest.retryLink==url?url:null;
            d.issue=status=Tr("Страница не ответила","Page not responding");
            settled=true;settleAfter=0;Wake();
        }else if(string.IsNullOrEmpty(url)){
            settled=true;settleAfter=0;Panel(Sheet.Start);
        }else if(resume&&Domain(web.CoreWebView2.Source)==host){
            success=true;status=address;firstVisible=true;settled=true;settleAfter=ms+95;Invalidate();
            Log("resumed tab");
            var v=web;
            var d=DeviceFor(v);
            string source=v.CoreWebView2.Source;
            if(DeviceChanged(d,source)&&d.canRefresh&&await PrepareDevice(v,source)
                    &&web==v&&!v.IsDisposed&&v.CoreWebView2.Source==source)v.Reload();
        }else await Navigate(url);
        Log("active "+(site==null?"browser":site.id)+" tabs="+tabs.Count);
    }
    bool startedView;
    async Task Navigate(string url){
        CancelHistory();
        var host=PublicHost(url);if(host==null){Hint(Tr("Нужен адрес HTTPS","HTTPS address required"));return;}
        active.retryOnly=false;
        allowedHosts.Add(host);
        current=Catalog.Match(url);
        generation++;firstVisible=false;success=false;
        trail.Clear();Dismiss();SetEdit(false);settled=false;address=host;status=Tr("Загрузка…","Loading…");
        active.url=url;
        await OpenSite(web,url);
    }
    async Task CloseTab(Page t){
        if(t==null)return;
        var was=active==t;
        if(was){DropCapture();if(parent!=null)ReturnToParent();active=null;}
        tabs.Remove(t);Discard(t);
        if(was)await Switch(tabs.FirstOrDefault()??NewPage());
        else Panel(Sheet.Recent);
        SaveTabs();
    }
    void PageReady(CoreWebView2 c){
        if(!DeckMode||active==null||active.view!=web||!success)return;
        var tab=active;
        var restore=tab.url==c.Source?tab.y:0;
        tab.retryOnly=false;tab.url=c.Source;tab.y=0;
        if(restore>0)ObserveLate(Bounded(c.ExecuteScriptAsync("window.scrollTo(0,"+restore+");void 0"),750));
        SaveTabs();
    }
    async Task TickTabs(){
        if(!DeckMode||active==null||Private||ms<nextSave||!settled||sheet!=Sheet.None||!success)return;
        nextSave=ms+4500;await ReadPosition();
        if(Catalog.prefs.restore)SaveTabs();
    }
    int ViewLimit(){return new[]{1,2,3,5}[Catalog.prefs.memory];}
    void ChangePrefs(){
        Wake();
        if(!Catalog.prefs.multi||Catalog.prefs.memory==0)
            foreach(var t in tabs.Skip(1).ToArray()){Discard(t);if(!Catalog.prefs.multi)tabs.Remove(t);}
        else {
            foreach(var t in tabs.Skip(ViewLimit()).ToArray())Discard(t);
            foreach(var t in tabs.Skip(1).Take(ViewLimit()-1)){
                t.stamp=++serial;
                if(t.asleep&&Catalog.prefs.memory==1)Expire(t,t.stamp);
            }
        }
        SaveTabs();
    }
    // Only the dedicated WebView2 profile is affected. Clearing never changes game files or pins.
    async Task ClearSiteData(){
        if(Private){Hint(Tr("Сначала выйди из приватной вкладки","Leave the private tab first"));return;}
        if(dialog||sheet!=Sheet.Erase||web?.CoreWebView2==null)return;
        dialog=true;
        try{
            if(parent!=null)ReturnToParent();
            var profile=web.CoreWebView2.Profile;
            foreach(var t in tabs.ToArray()){
                if(t==active)continue;
                Discard(t);
                tabs.Remove(t);
            }
            warm=null;
            if(active!=null){active.url=null;active.y=0;active.retryOnly=false;}
            SaveTabs();allowedHosts.Clear();DropCapture();
            web.CoreWebView2.Stop();web.CoreWebView2.IsMuted=true;
            Panel(Sheet.Erase);Wake();
            await Bounded(profile.ClearBrowsingDataAsync(),3500);
            Catalog.ClearIcons();
            Catalog.prefs.deviceModes.Clear();
            if(!Catalog.Save())Log("device settings reset not persisted");
            if(IsDisposed)return;
            foreach(var t in tabs)Discard(t);
            tabs.Clear();active=null;
            await Switch(NewPage());
            Hint(Tr("Данные сайтов удалены","Site data cleared"));
            Log("site data cleared");
        }catch(Exception e){
            Log("clear failed: "+e.GetType().Name);
            if(!IsDisposed){Panel(Sheet.Start);Hint(Tr("Не удалось очистить данные","Could not clear site data"));}
        }finally{dialog=false;}
    }
}
