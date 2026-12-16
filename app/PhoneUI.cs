// iFruitDeck. Local chrome, navigation policy, mobile layout and user-initiated actions.
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class Phone {
    enum Sheet { None, Link, Files, Edit, Album, Approve, Context, Start, Tools, Keys, Options, Recent, Library, Manage, Erase, Device, Palette, Motion }
    Sheet sheet;
    string pending, pendingOrigin, address="ViceFi", hint, mockClip="";
    int node, hintUntil, lastGesture=-10000, generation;
    bool mobile, blocked, dialog;
    readonly HashSet<string> allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    FileOffer fileOffer;
    sealed class FileOffer {
        internal WebView2 owner;
        internal int epoch,backend;
        internal ulong leaseId;
        internal string origin,frame;
        internal string[] accept;
        internal bool multiple;
    }
    int chooserRequest;
    static readonly string[] knownTypes=("jpg jpeg png gif webp bmp avif heic heif tiff tif ico svg apng "+
        "mp4 m4v webm mov avi mkv mpg mpeg 3gp ogv mp3 m4a aac wav ogg flac opus pdf "+
        "txt rtf csv md log html xml json doc docx odt xls xlsx ods ppt pptx zip rar 7z tar gz").Split(' ');
    static string Mime(string ext){
        switch(ext.ToLowerInvariant()){
            case "avif":case "heic":case "heif":case "apng":case "webp":return "image/"+ext;
            case "mkv":return "video/x-matroska";
            case "mov":return "video/quicktime";
            case "mp4":case "m4v":return "video/mp4";
            case "webm":return "video/webm";
            case "ogg":case "opus":return "audio/ogg";
            case "md":return "text/markdown";
            case "json":return "application/json";
            default:return System.Web.MimeMapping.GetMimeMapping("upload."+ext).ToLowerInvariant();
        }
    }
    static bool Accepts(string[] allowed,string name){
        if(allowed.Length==0)return true;
        name=name.ToLowerInvariant();
        var mime=Mime(Path.GetExtension(name).TrimStart('.'));
        return allowed.Any(a=>a=="*/*"||a.StartsWith(".")&&name.EndsWith(a,StringComparison.Ordinal)||
            a==mime||a.EndsWith("/*")&&mime.StartsWith(a.Substring(0,a.Length-1),StringComparison.Ordinal)||
            a=="image/jpg"&&mime=="image/jpeg");
    }
    static string FileMask(FileOffer f,bool album){
        if(f.accept.Length==0&&!album)return Tr("Все файлы|*.*","All files|*.*");
        var list=knownTypes.Select(x=>"."+x).Concat(f.accept.Where(t=>t.StartsWith(".")))
            .Distinct().Where(x=>Accepts(f.accept,"f"+x)&&(!album||Mime(x.Substring(1)).StartsWith("image/")))
            .Select(x=>"*"+x).ToArray();
        return list.Length>0?Tr("Подходящие файлы|","Matching files|")+string.Join(";",list)+Tr("|Все файлы|*.*","|All files|*.*"):Tr("Все файлы|*.*","All files|*.*");
    }
    bool StillHere(FileOffer f){
        return f!=null&&!Expired&&!paused&&!IsDisposed&&!recovering&&web==f.owner&&web!=null&&!web.IsDisposed&&
            generation==f.epoch&&session==f.leaseId&&(session==0||IsAlive(session))&&
            (fixture||Trusted(f.origin))&&web.CoreWebView2?.Source==f.origin;
    }
    async Task ReadOffer(FileOffer f){
        if(!StillHere(f))throw new InvalidOperationException();
        var view=f.owner.CoreWebView2;
        var raw=await Bounded(view.CallDevToolsProtocolMethodAsync("Page.getFrameTree","{}"),2400);
        var tree=(Dictionary<string,object>)json.Deserialize<Dictionary<string,object>>(raw)["frameTree"];
        var frame=(Dictionary<string,object>)tree["frame"];
        if(!StillHere(f)||(string)frame["id"]!=f.frame)throw new InvalidOperationException();
        raw=await Bounded(view.CallDevToolsProtocolMethodAsync("DOM.describeNode",json.Serialize(new{backendNodeId=f.backend,depth=0})),2400);
        var desc=(Dictionary<string,object>)json.Deserialize<Dictionary<string,object>>(raw)["node"];
        if(!StillHere(f)||!string.Equals(desc["localName"] as string,"input",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        var attr=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var items=((System.Collections.IEnumerable)desc["attributes"]).Cast<object>().Select(o=>o.ToString()).ToArray();
        for(int i=1;i<items.Length;i+=2)attr[items[i-1]]=items[i];
        string type,filters;
        if(!attr.TryGetValue("type",out type)||!string.Equals(type,"file",StringComparison.OrdinalIgnoreCase)||
           attr.ContainsKey("disabled")||attr.ContainsKey("webkitdirectory"))throw new InvalidOperationException();
        attr.TryGetValue("accept",out filters);
        f.accept=(filters??"").ToLowerInvariant().Split(',').Select(k=>k.Trim()).Where(k=>
            System.Text.RegularExpressions.Regex.IsMatch(k,@"^(?:\.[a-z0-9][a-z0-9._+-]{0,40}|[a-z0-9.+-]+/[a-z0-9.+*-]+|\*/\*)$")).Take(128).ToArray();
        f.multiple=f.multiple&&attr.ContainsKey("multiple");
    }
    static string PublicHost(string value){
        Uri u;
        if(string.IsNullOrEmpty(value)||value.Length>8192||value.IndexOf('\\')>=0||value.Any(char.IsControl)||
           !Uri.TryCreate(value,UriKind.Absolute,out u)||u.Scheme!="https"||!u.IsDefaultPort||
           u.UserInfo.Length!=0||u.IsLoopback||u.HostNameType!=UriHostNameType.Dns)return null;
        string host;
        try{host=u.IdnHost.ToLowerInvariant();}catch(UriFormatException){return null;}
        if(!host.Contains(".")||host.EndsWith(".")||host.EndsWith(".local")||host.EndsWith(".localhost")||
           host.EndsWith(".internal")||host.EndsWith(".lan")||host.Split('.').Any(x=>x.Length==0))return null;
        return host;
    }
    bool Trusted(string uri){
        var h=PublicHost(uri);
        return h!=null&&allowedHosts.Contains(h);
    }
    bool CanNavigate(string uri){
        return PublicHost(uri)!=null&&(Trusted(uri)||
                (DeckMode&&active!=null&&(active.key.StartsWith("tab-")||!Catalog.prefs.askShortcuts)));
    }
    void Hint(string text){hint=text;hintUntil=ms+1700;Wake();}
    // A blocked handoff must not look like a broken key. No reading of video
    // IDs, links, or page text. Count distinct, user-driven forward swipes
    // only. Later continuation is a player choice, never a forced reload.
    static string VersionHint {get{return Tr("Меню → Версия сайта","Menu → Site mode");}}
    bool FeedHelp(){
        if(!DeckMode||web==null||web.IsDisposed||web.CoreWebView2==null||Private||parent!=null)return false;
        var state=DeviceFor(web);
        return state.offerHelp && state.mode=="mobile" && IsTikTokHost(PublicHost(web.CoreWebView2.Source));
    }
    void ClearFeedHint(){
        if(hint==VersionHint){hintUntil=0;hint=null;Wake();}
    }
    void NoteFeedLimit(WebView2 v){
        if(v!=web||v.IsDisposed||Private||!DeckMode||parent!=null||!success||!settled||
           editing||dialog||paused||sheet!=Sheet.None||!IsFeed||!IsTikTokHost(PublicHost(v.CoreWebView2.Source)))return;
        var d=DeviceFor(v);
        if(d.mode!="mobile"||d.offerHelp||!d.forwardPending)return;
        d.forwardPending=false;
        if(unchecked((uint)(ms-d.forwardAt))>3200u)return;
        if(!d.hadHandoff||unchecked((uint)(ms-d.handoffAt))>60000u){
            d.hadHandoff=true;d.handoffAt=ms;return;
        }
        d.offerHelp=true;
        if(hintUntil<=ms){Hint(VersionHint);hintUntil=ms+4300;}
    }
    void Dismiss(){
        contextPage=null;contextImage=null;contextLink=null;contextItems.Clear();
        if(pointerOwner!=null)ReleasePointer();
        plusAt=-1;
        ClearFeedHint();
        RestoreViewport();
        fileOffer=null;ClearShot();sheet=Sheet.None;pending=pendingOrigin=null;node=0;pointerDown=false;Wake();
    }
    static int StoreBit(string uri){
        switch(PublicHost(uri)){
            case "play.google.com":return 1;
            case "apps.apple.com":return 2;
            // TikTok app handoff observed between clips. No wildcard on OneLink.
            case "snssdk1233.onelink.me":return 4;
            default:return 0;
        }
    }
    // Applies to the top-level web view, before trusted-host shortcuts.
    // A link tap may still follow the normal host policy. An automatic store
    // jump must not replace the feed, even in an ordinary browser tab.
    bool AutomaticStore(WebView2 v,string uri,bool user,bool popup){
        var d=DeviceFor(v);
        string manual=d.manualStore;
        if(!popup)d.manualStore=null;
        if(StoreBit(uri)==0||!IsTikTokHost(Domain(v.CoreWebView2.Source)))return false;
        int elapsed=unchecked(ms-d.manualAt);
        if(!popup&&elapsed>=0&&elapsed<=2000&&manual==uri)return false;
        int sinceTap=unchecked(ms-d.lastPageTap);
        if(user&&sinceTap>=0&&sinceTap<=900)return false;
        NoteFeedLimit(v);
        return true;
    }
    void CancelOffer(){
        if(sheet==Sheet.Link&&StoreBit(pending)!=0)DeviceFor(web).lastPageTap=-10000;
        Dismiss();blocked=false;
        if(!DeckMode||settled)return;
        DeviceFor(web).inFlight=false;
        if(PublicHost(web.CoreWebView2.Source)!=null){
            address=Domain(web.CoreWebView2.Source);
            success=true;settled=true;settleAfter=ms+90;
            active.url=web.CoreWebView2.Source;
        }else{
            generation++;active.url=null;settled=true;settleAfter=0;Panel(Sheet.Start);
        }
    }
    void Offer(string uri){
        string h=PublicHost(uri);
        if(h==null||h.Length>60){if(DeckMode&&blocked&&!settled&&sheet==Sheet.None)CancelOffer();Hint(Tr("Адрес недоступен","Address unavailable"));return;}
        if(sheet!=Sheet.None||dialog)return;
        pending=uri;sheet=Sheet.Link;pointerDown=false;Wake();
    }
    static void Label(Graphics g,string txt,float size,Color colour,int x,int y,int w,int h,FontStyle style=FontStyle.Regular){
        using(var f=new Font("Segoe UI",size,style,GraphicsUnit.Pixel))
        using(var b=new SolidBrush(colour))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter})
            g.DrawString(txt,f,b,new RectangleF(x,y,w,h),fmt);
    }
const int ForwardLeft=62,RefreshLeft=120,AddressLeft=181,TabsLeft=367,MenuLeft=434;
    void BrowserBar(Graphics g){
        const int y=H-Bar,cy=y+38;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using(var fill=new SolidBrush(canvas))g.FillRectangle(fill,0,y,W,Bar);
        using(var p=new Pen(rule,2))g.DrawLine(p,0,y,W,y);
        bool forward=!recovering&&web!=null&&!web.IsDisposed&&web.CanGoForward;
        bool loading=Waiting;
        using(var pen=new Pen(ink,3.4f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
            g.DrawLines(pen,new[]{new Point(38,cy-12),new Point(25,cy),new Point(38,cy+12)});
            if(editing){
                Round(g,paper,65,y+10,282,56,17);
                LineCenter(g,Tr("Правка текста","Editing text"),70,y+10,272,56,20,ink);
                Label(g,Tr("Готово","Done"),21,accent,408,y+8,100,60,FontStyle.Bold);
                return;
            }
            pen.Color=forward?ink:rule;
            g.DrawLines(pen,new[]{new Point(85,cy-12),new Point(98,cy),new Point(85,cy+12)});
            pen.Color=CanRefresh?ink:rule;
            if(loading){
                g.DrawLine(pen,141,cy-9,159,cy+9);
                g.DrawLine(pen,141,cy+9,159,cy-9);
            }else{
                g.DrawArc(pen,137,cy-13,26,26,8,302);
                g.DrawLines(pen,new[]{new Point(152,cy-7),new Point(161,cy-7),new Point(161,cy-16)});
            }
            pen.Color=ink;pen.Width=3;
            for(int i=-1;i<=1;i++)g.DrawLine(pen,456,cy+i*9,484,cy+i*9);
            if(Catalog.prefs.multi){
                pen.Width=2.4f;
                g.DrawRectangle(pen,382,cy-17,34,34);
                Label(g,Math.Max(1,tabs.Count).ToString(),18,ink,382,cy-17,34,34,FontStyle.Bold);
            }
            int width=(Catalog.prefs.multi?TabsLeft:MenuLeft)-AddressLeft-6;
            Round(g,paper,AddressLeft+2,y+10,width,56,17);
            if(Private)using(var mark=new SolidBrush(accent))g.FillEllipse(mark,AddressLeft+8,cy-4,8,8);
            if(loading){
                pen.Color=accent;pen.Width=3;
                g.DrawArc(pen,AddressLeft+23,cy-9,18,18,(ms%880)*360/880,245);
                LineCenter(g,Tr("Загрузка","Loading"),AddressLeft+46,y+10,width-50,56,19,ink);
            }else{
                var text=address??"";
                int budget=width-(Private?29:20);
                using(var font=new Font("Segoe UI",18,GraphicsUnit.Pixel)){
                    if(g.MeasureString(text,font).Width>budget+6){
                        while(text.Length>1&&g.MeasureString("…"+text,font).Width>budget+6)text=text.Substring(1);
                    }
                }
                if(text!=address)text="…"+text;
                LineCenter(g,text,AddressLeft+(Private?18:6),y+10,budget+7,56,18,ink);
            }
        }
        if(ms<hintUntil&&!string.IsNullOrEmpty(hint)){
            Round(g,paper,19,y-62,W-38,52,14);
            LineCenter(g,hint,27,y-62,W-54,52,18,ink);
        }
    }
    // Chromium renders pages, not this layer. Only the host can approve new origins.
    void Composite(){
        if(closingPad&&ms-foldSince>=165)closingPad=false;
        bool livePage=PageKeys||sheet==Sheet.None||sheet==Sheet.Context;
        if(sheet==Sheet.None&&!closingPad)return;
        using(var bmp=new Bitmap(W,H,PixelFormat.Format32bppArgb)){
            if(livePage){
                var frame=bmp.LockBits(new Rectangle(0,0,W,H),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try{Marshal.Copy(sheet==Sheet.Context?(contextImage??pixels):pixels,0,frame.Scan0,pixels.Length);}finally{bmp.UnlockBits(frame);}
            }
            using(var g=Graphics.FromImage(bmp)){
                g.SmoothingMode=SmoothingMode.AntiAlias;
                if(!livePage)g.Clear(Color.FromArgb(20,22,25));
                g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                if(PageKeys){
                    using(var body=new SolidBrush(canvas))g.FillRectangle(body,0,KeyTop,W,KeysHeight);
                    DrawKeys(g);
                }else if(sheet==Sheet.Context)PaintContext(g);
                else if(sheet==Sheet.None){}
                else if(IsPanel)PanelPaint(g);else if(sheet==Sheet.Album||sheet==Sheet.Approve){ AlbumPaint(g); }else{
                bool link=sheet==Sheet.Link, file=sheet==Sheet.Files;
                string[] options=link?new[]{Tr("Открыть в телефоне","Open on phone"),Tr("Отмена","Cancel")}:file?
                    (showExportFolder?new[]{Tr("Галерея игры","Game gallery"),Tr("Выбрать с ПК","Choose from PC"),Tr("Снимки из папки экспорта","Exported photos"),Tr("Отмена","Cancel")}:
                        new[]{Tr("Галерея игры","Game gallery"),Tr("Выбрать с ПК","Choose from PC"),Tr("Отмена","Cancel")}):
                    new[]{Tr("Выделить всё","Select all"),Tr("Копировать","Copy"),Tr("Вырезать","Cut"),Tr("Вставить","Paste"),Tr("Отмена","Cancel")};
                Label(g,link?Tr("Другой сайт","External link"):file?Tr("Прикрепить файл","Attach file"):Tr("Текст","Text"),28,Color.White,8,186,496,60,FontStyle.Bold);
                Label(g,link?PublicHost(pending):file?Tr("Получатель: ","Recipient: ")+PublicHost(pendingOrigin):Tr("Буфер обмена Windows","Windows clipboard"),
                      20,Color.Gainsboro,20,245,472,106);
                for(int i=0;i<options.Length;i++){
                    int y=362+i*81;
                    using(var b=new SolidBrush(Color.FromArgb(39,44,47)))g.FillRectangle(b,32,y,448,73);
                    Label(g,options[i],23,i+1==options.Length?Color.Gainsboro:C("#9DC6FF"),32,y,448,73);
                }
                if(file)Label(g,Tr("Файл может загрузиться на сайт сразу после выбора.","The upload may start as soon as you select the file."),18,Color.Silver,41,707,430,100);
                }
                if(closingPad&&(sheet==Sheet.None||sheet==Sheet.Start))DrawPad(g,true);
            }
            var p=bmp.LockBits(new Rectangle(0,0,W,H),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{Marshal.Copy(p.Scan0,pixels,0,pixels.Length);}finally{bmp.UnlockBits(p);}
        }
    }
    void Header(int x){
        if(!ready||dialog)return;
        if(editing){
            if(x<65||x>=408)_=Blur();else{sheet=Sheet.Edit;Wake();}
        }else if(x<ForwardLeft){
            Previous();
        }else if(x<RefreshLeft){HistoryStep(true);}
        else if(x<AddressLeft){if(CanRefresh)ReloadOrStop();}
        else if(x>=MenuLeft)Panel(Sheet.Tools);
        else if(x>=TabsLeft&&Catalog.prefs.multi)Panel(Sheet.Recent);
        else if(DeckMode)EditAddress();
    }
    WebView2 contextPage;
    int contextEpoch,contextUntil,contextLeft,contextTop;
    string contextLink;
    byte[] contextImage;
    readonly System.Collections.Generic.List<Tuple<string,string>> contextItems=new System.Collections.Generic.List<Tuple<string,string>>();
    async Task ContextPress(int x,int y){
        if(!settled||paused||Expired||pointerDown||web==null||web.IsDisposed||
           x<0||x>=W||y<0||y>=H-Bar||sheet!=Sheet.None&&!PageKeys)return;
        if(PageKeys){
            if(y>=KeyTop)return;
            Dismiss();
        }
        var owner=web;int epoch=generation;
        contextPage=owner;contextEpoch=epoch;contextUntil=ms+1600;
        contextLeft=Math.Max(12,Math.Min(W-396,x-48));contextTop=y+12;
        var core=owner.CoreWebView2;
        lastGesture=ms;
        try{
            await Bounded(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                json.Serialize(new{type="mousePressed",x,y,button="right",buttons=2,clickCount=1})),850);
        }finally{
            if(!owner.IsDisposed&&owner==web&&generation==epoch)
                await Bounded(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    json.Serialize(new{type="mouseReleased",x,y,button="right",buttons=0,clickCount=1})),850);
        }
    }
    void ContextRequest(WebView2 owner,CoreWebView2ContextMenuRequestedEventArgs e){
        // Chromium only requests its default menu after uncancelled contextmenu.
        e.Handled=true;
        if(owner!=web||owner!=contextPage||contextEpoch!=generation||ms>contextUntil||
           paused||Expired||dialog||sheet!=Sheet.None||IsDisposed)return;
        contextUntil=0;
        var t=e.ContextMenuTarget;
        contextItems.Clear();contextLink=null;
        if(t.IsEditable)contextItems.Add(Tuple.Create("paste",Tr("Вставить","Paste")));
        if(t.HasSelection||t.IsEditable)contextItems.Add(Tuple.Create("copy",Tr("Копировать","Copy")));
        if(t.IsEditable){
            contextItems.Add(Tuple.Create("cut",Tr("Вырезать","Cut")));
            contextItems.Add(Tuple.Create("selectAll",Tr("Выделить всё","Select all")));
        }
        if(t.HasLinkUri&&t.LinkUri!=null&&t.LinkUri.Length<=8192&&PublicHost(t.LinkUri)!=null){
            contextLink=t.LinkUri;
            contextItems.Add(Tuple.Create("open",Tr("Открыть в новой вкладке","Open in new tab")));
            contextItems.Add(Tuple.Create("link",Tr("Скопировать ссылку","Copy link")));
        }
        if(contextItems.Count==0)return;
        contextItems.Add(Tuple.Create("dismiss",Tr("Отмена","Cancel")));
        contextTop=Math.Max(16,Math.Min(contextTop,H-Bar-contextItems.Count*68-26));
        contextImage=(byte[])pixels.Clone();sheet=Sheet.Context;Wake();
    }
    void PaintContext(Graphics g){
        using(var shade=new SolidBrush(Color.FromArgb(78,0,0,0)))g.FillRectangle(shade,0,0,W,H);
        Round(g,canvas,contextLeft,contextTop,384,contextItems.Count*68+16,20);
        for(int i=0;i<contextItems.Count;i++){
            int y=contextTop+8+i*68;
            Round(g,paper,contextLeft+8,y,368,64,12);
            Line(g,contextItems[i].Item2,contextLeft+24,y,340,64,22,i==contextItems.Count-1?muted:ink);
        }
    }
    async Task SelectContext(int x,int y){
        int dy=y-contextTop-8;
        string action=x>=contextLeft+8&&x<contextLeft+376&&dy>=0&&dy/68<contextItems.Count&&dy%68<64?
            contextItems[dy/68].Item1:"dismiss";
        bool valid=contextPage==web&&contextEpoch==generation&&!paused&&!Expired;
        string link=contextLink;
        Dismiss();gamepad=false;
        if(!valid||action=="dismiss")return;
        if(action=="open"){
            if(!Catalog.prefs.multi||tabs.Count>=12){Hint(Tr("Нет места для новой вкладки","No room for another tab"));return;}
            if(link==null||PublicHost(link)==null)return;
            var tab=NewPage(null,Private);tab.url=link;await Switch(tab);
        }else if(action=="link"){
            if(link!=null){Clipboard.SetText(link,TextDataFormat.UnicodeText);Hint(Tr("Ссылка скопирована","Link copied"));}
        }else await Edit(action);
    }
    async Task PanelClick(int x,int y) {
        if(sheet==Sheet.Context){await SelectContext(x,y);return;}
        if(sheet==Sheet.Album||sheet==Sheet.Approve){await AlbumClick(x,y);return;}
        if(x<32||x>=480||y<362||(y-362)%81>=73)return;
        int n=(y-362)/81; var option=sheet;
        string uri=pending, origin=pendingOrigin;int id=node;
        if(option==Sheet.Link&&n!=0){CancelOffer();return;}
        var offer=fileOffer;
        if(option==Sheet.Files&&n==0){
            if(!StillHere(offer)){Dismiss();Hint(Tr("Выберите заново","Choose again"));return;}
            if(!Accepts(offer.accept,"photo.jpg")&&!Accepts(offer.accept,"photo.jpeg")&&!Accepts(offer.accept,"photo.png")){
                Dismiss();Hint(Tr("Сайт не принимает фото из галереи","This site does not accept gallery photos"));return;
            }
            OpenAlbum();return;
        }
        Dismiss();
        if(option==Sheet.Link && n==0 && !fixture){
            string host=PublicHost(uri);
            if(host!=null){allowedHosts.Add(host);await OpenSite(web,uri);}
        } else if(option==Sheet.Edit && n<4){
            await Edit(new[]{"selectAll","copy","cut","paste"}[n]);
        } else if(option==Sheet.Files&&(n==1||(n==2&&showExportFolder))&&!fixture&&StillHere(offer)){
            await Pick(n==2,offer);
        }
    }
    bool showExportFolder;
    static string Gallery(){
        string folder=Environment.GetEnvironmentVariable("DECK_GALLERY");
        if(string.IsNullOrEmpty(folder))folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"iFruitDeck");
        return Path.IsPathRooted(folder)&&!folder.StartsWith(@"\\")&&Directory.Exists(folder)?folder:null;
    }
    async Task Pick(bool gallery,FileOffer offer){
        var folder=gallery?Gallery():Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if(gallery&&folder==null){Hint(Tr("Нет папки галереи","Gallery folder not found"));return;}
        dialog=true;
        try{
            using(var owner=new Form{StartPosition=FormStartPosition.CenterScreen,Size=new Size(2,2),ShowInTaskbar=false,TopMost=true,FormBorderStyle=FormBorderStyle.None})
            using(var dlg=new OpenFileDialog{InitialDirectory=folder,CheckFileExists=true,CheckPathExists=true,
                Multiselect=offer.multiple,RestoreDirectory=true,DereferenceLinks=false,Filter=FileMask(offer,gallery),
                Title="ViceFi • "+PublicHost(offer.origin)}){
                owner.Show();owner.Activate();
                if(dlg.ShowDialog(owner)!=DialogResult.OK||!StillHere(offer))return;
                var paths=dlg.FileNames;
                if(paths.Length<1||(!offer.multiple&&paths.Length!=1)){Hint(Tr("Нужен один файл","Choose one file"));return;}
                foreach(var path in paths){
                    var file=new FileInfo(path);
                    if(!LocalFile(file)||!Accepts(offer.accept,file.Name)||
                       (gallery&&!Mime(file.Extension.TrimStart('.').ToLowerInvariant()).StartsWith("image/"))){
                        Hint(Tr("Проверьте тип и расположение файла","Check the file type and location"));return;
                    }
                }
                var names=string.Join("\n",paths.Take(6).Select(path=>Path.GetFileName(path)));
                if(paths.Length>6)names+=Tr("\n… ещё ","\n… and ")+(paths.Length-6);
                string recipient=PublicHost(offer.origin);
                if(string.IsNullOrEmpty(recipient))return;
                string question=paths.Length==1?Tr("Передать файл «","Send file “")+names+Tr("» сайту ","” to ")+recipient+"?":
                    Tr("Передать выбранные файлы сайту ","Send selected files to ")+recipient+Tr("?\n\nВсего: ","?\n\nTotal: ")+paths.Length+"\n"+names;
                if(MessageBox.Show(owner,question,"ViceFi",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                await ChooseFiles(offer,paths);
            }
        }catch(Exception){Hint(Tr("Не удалось прикрепить. Выберите заново","Could not attach. Choose again"));}
        finally{dialog=false;Wake();}
    }
    static bool LocalFile(FileInfo file){
        string path=file.FullName;
        return !path.StartsWith(@"\\")&&file.Exists&&(file.Attributes&FileAttributes.ReparsePoint)==0&&
            !file.Extension.Equals(".lnk",StringComparison.OrdinalIgnoreCase)&&path.IndexOf(':',2)<0;
    }
    async Task ChooseFiles(FileOffer offer,string[] paths){
        await ReadOffer(offer);
        if(!StillHere(offer)||paths.Length==0||(!offer.multiple&&paths.Length!=1)||
            paths.Any(path=>!LocalFile(new FileInfo(path))||!Accepts(offer.accept,path)))
            throw new InvalidOperationException();
        await Bounded(offer.owner.CoreWebView2.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles",
            json.Serialize(new{backendNodeId=offer.backend,files=paths})),4000);
    }
    async void FileRequested(WebView2 owner,string args){
        try{
            if(owner!=web||paused||dialog||IsDisposed||sheet!=Sheet.None||Expired)return;
            if(!fixture&&unchecked((uint)(ms-lastGesture))>4500){Hint(Tr("Нажмите выбор файла ещё раз","Open the file picker again"));return;}
            var ev=json.Deserialize<Dictionary<string,object>>(args);
            var f=new FileOffer{owner=owner,epoch=generation,leaseId=session,origin=owner.CoreWebView2.Source,
                backend=Convert.ToInt32(ev["backendNodeId"]),frame=(string)ev["frameId"],
                multiple=string.Equals((string)ev["mode"],"selectMultiple",StringComparison.OrdinalIgnoreCase)};
            if(!StillHere(f)||f.backend<=0){Hint(Tr("Выбор для этого сайта недоступен","File picker unavailable on this site"));return;}
            int request=++chooserRequest;
            await ReadOffer(f);
            if(request!=chooserRequest||sheet!=Sheet.None||dialog||!StillHere(f))return;
            if(fixture&&!albumTest){
                string sample=Path.Combine(Environment.CurrentDirectory,"fixture.png");
                if(File.Exists(sample))await ChooseFiles(f,new[]{sample});
                return;
            }
            ReleasePointer();SetEdit(false);fileOffer=f;
            showExportFolder=Gallery()!=null&&(Accepts(f.accept,"photo.jpg")||Accepts(f.accept,"photo.jpeg")||Accepts(f.accept,"photo.png"));
            pendingOrigin=f.origin;node=f.backend;sheet=Sheet.Files;Wake();
        }catch(Exception){if(!IsDisposed)Hint(Tr("Не удалось открыть выбор файлов","Could not open file picker"));}
    }
    async Task Insert(string s){
        if(!string.IsNullOrEmpty(s)&&s.Length<=65536)
            await Bounded(web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.insertText",json.Serialize(new{text=s})),1100);
    }
    async Task Edit(string cmd){
        var c=web.CoreWebView2; int epoch=generation;
        await CheckEdit();
        if(epoch!=generation||IsDisposed||(!editing && cmd!="copy" && cmd!="selectAll"))return;
        if(cmd=="paste"){
            if(fixture){await Insert(mockClip);return;}
            if(!Trusted(c.Source))return;
            if(Clipboard.ContainsText()){
                var s=Clipboard.GetText(TextDataFormat.UnicodeText);
                if(s.Length>65536){Hint(Tr("Слишком длинный текст","Text is too long"));return;}
                if(epoch==generation&&editing)await Insert(s);
            }else if(Clipboard.ContainsImage()){
                // Invoke Chromium's normal paste command, not a file upload.
                await Bounded(c.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"rawKeyDown\",\"modifiers\":2,\"key\":\"v\",\"code\":\"KeyV\",\"windowsVirtualKeyCode\":86}"),1100);
                await Bounded(c.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"keyUp\",\"key\":\"v\",\"code\":\"KeyV\",\"windowsVirtualKeyCode\":86}"),1100);
            }
            return;
        }
        if(cmd=="copy"||cmd=="cut"){
            if(!fixture&&!Trusted(c.Source))return;
            var v=await Bounded(c.ExecuteScriptAsync("(()=>{let a=document.activeElement;if(a?.type==='password')return '';return typeof a?.selectionStart==='number'?a.value.slice(a.selectionStart,a.selectionEnd):String(window.getSelection())})()"),1100);
            if(IsDisposed||epoch!=generation||v=="null")return;
            string selected=json.Deserialize<string>(v);
            if(string.IsNullOrEmpty(selected)||selected.Length>65536)return;
            if(fixture)mockClip=selected;else Clipboard.SetText(selected,TextDataFormat.UnicodeText);
            if(cmd=="cut")await Bounded(c.ExecuteScriptAsync("document.execCommand('delete')"),1100);
            Hint(cmd=="cut"?Tr("Вырезано","Cut"):Tr("Скопировано","Copied"));return;
        }
        if(cmd=="undo"||cmd=="redo"||cmd=="selectAll")
            await Bounded(c.ExecuteScriptAsync("document.execCommand('"+cmd+"')"),1100);
    }
    // Hold the previous frame until the new document has a stable, fitted
    // viewport. Never animate page zoom after the first frame is presented.
    bool settled, firstVisible;
    int settleAfter;
    string firstLayout;
    int settling=-1;
    async Task Settle(WebView2 owned,int epoch) {
        try {
            if(owned!=web||epoch!=generation||IsDisposed||settled)return;
            if(settling==epoch)return;
            settling=epoch;
            if(!fixture){
                await Task.Delay(165);
                if(owned!=web||epoch!=generation||IsDisposed||settled)return;
            }
            // Attaching a new window can discard its device scale while
            // retaining the mobile UA and touch settings. Restore the child's
            // own metrics before it becomes visible, without reloading the URL.
            if(!fixture && parent!=null && !owned.IsDisposed && !paused){
                string source=owned.CoreWebView2.Source;
                if(PublicHost(source)!=null){
                    await Bounded(PrepareDevice(owned,source,true),900);
                    if(owned!=web||epoch!=generation||IsDisposed||owned.IsDisposed||paused||settled)return;
                }
            }
            string result=null;
            double zoom=(!fixture&&(current==Catalog.Browser||DeviceFor(owned).mode=="desktop"))?1d:current.zoom;
            var scales=new[]{zoom,1.20,1.12,1d}.Where(x=>x<=zoom&&(current.fit||x==zoom)).Distinct().ToArray();
            for(int i=0;i<20;i++){
                if(owned!=web||epoch!=generation||IsDisposed||settled)return;
                result=await Bounded(owned.CoreWebView2.ExecuteScriptAsync(@"(()=>{
                  let r=document.documentElement;
                  if(!r||!document.body||document.readyState==='loading')return 'wait';
                  if(document.fonts&&document.fonts.status==='loading'&&performance.now()<1500)return 'wait';
                  const fits=()=>r.scrollWidth<=r.clientWidth+2;
                  let s=document.getElementById('deck-tune');
                  if(!s){s=document.createElement('style');s.id='deck-tune';document.head?.appendChild(s);}
                  s.textContent='"+(current.hideScrollbars?"*{scrollbar-width:none!important}*::-webkit-scrollbar{display:none!important}":"")+(current.wrapText?":root,body{min-width:0!important;max-width:100%}body{margin-inline:0}.messageText,.message-body,.bbWrapper,article{overflow-wrap:anywhere;min-width:0}":"")+@"';
                  const old=r.style.getPropertyValue('zoom'), priority=r.style.getPropertyPriority('zoom');
                  if(!old||old==='normal'||old==='1'){
                  for(const value of "+json.Serialize(scales)+@"){
                    r.style.setProperty('zoom',value,'important');
                    if(fits())break;
                  }
                  if(!fits()){if(old)r.style.setProperty('zoom',old,priority);else r.style.removeProperty('zoom');}
                  }
                  return [getComputedStyle(r).zoom,innerWidth,r.scrollWidth,r.clientWidth].join('/');
                })()"),950);
                if(result!=null&&result.Contains("/"))break;
                await Task.Delay(50);
            }
            if(owned!=web||epoch!=generation||IsDisposed||settled)return;
            firstLayout=result;
            settleAfter=ms+85;
            firstVisible=true;settled=true;Wake();
            if(Catalog.QA||test||Environment.GetEnvironmentVariable("PD_TRACE")=="1")
                Console.Error.WriteLine("iFruitDeck layout: ready "+firstLayout);
        }catch(Exception){
            if(Catalog.QA)Log("settle interrupted");
            if(owned==web&&epoch==generation&&!IsDisposed&&!settled){
                settleAfter=ms+120;firstVisible=true;settled=true;Wake();
            }
        }
    }
    async Task MobileLayout(WebView2 owner,CoreWebView2 c){
        c.Profile.PreferredColorScheme=Catalog.prefs.light?CoreWebView2PreferredColorScheme.Light:CoreWebView2PreferredColorScheme.Dark;
        if(fixture){
            await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
                json.Serialize(new{width=0,height=0,deviceScaleFactor=0,mobile=true,screenWidth=W,screenHeight=H-Bar})),1100);
            mobile=true;
            await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
                json.Serialize(new{enabled=true,maxTouchPoints=5})),1100);
            await Bounded(c.AddScriptToExecuteOnDocumentCreatedAsync(PhoneViewport),1100);
        }
        try{
            var d=DeviceFor(owner);
            await Bounded(c.CallDevToolsProtocolMethodAsync("Page.enable","{}"),2600);
            d.chooser=c.GetDevToolsProtocolEventReceiver("Page.fileChooserOpened");
            d.chooser.DevToolsProtocolEventReceived+=(sender,args)=>{
                if(!IsDisposed&&!paused&&web==owner)
                    FileRequested(owner,args.ParameterObjectAsJson);
            };
            await Bounded(c.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog","{\"enabled\":true}"),2300);
        }catch(Exception){Hint(Tr("Выбор средствами ОС","System file picker"));}
    }
    // Each tab and each popup has its own DevTools target. Do not copy a UA between them.
    sealed class DeviceState {
        internal CoreWebView2DevToolsProtocolEventReceiver chooser;
        internal readonly System.Threading.SemaphoreSlim gate=new System.Threading.SemaphoreSlim(1);
        internal string mode, viewportScript, major, pendingRequest;
        internal int height, width, ticket;
        internal bool canRefresh,inFlight,browserError,mobileAgent;
        internal ulong navigation;
        internal int due;
        internal string issue,requestUrl,retryUrl;
        internal string manualStore;
        internal int manualAt, lastPageTap=-10000;
        internal int forwardAt,handoffAt;
        internal bool forwardPending,hadHandoff,offerHelp;
        internal void ResetFeed(){forwardPending=hadHandoff=offerHelp=false;}
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebView2,DeviceState> devices=
        new System.Runtime.CompilerServices.ConditionalWeakTable<WebView2,DeviceState>();
    DeviceState DeviceFor(WebView2 v){return devices.GetValue(v,_=>new DeviceState());}
    static bool IsDevice(string x){return x=="mobile"||x=="hybrid"||x=="desktop";}
    static string DefaultDevice(string url){
        if(IsTikTokHost(Domain(url)))return "hybrid";
        var site=Catalog.Match(url);
        if(IsDevice(site.deviceMode))return site.deviceMode;
        if(!site.mobile)return "desktop";
        return "mobile";
    }
    static bool UsesWideHybrid(string url){
        return IsTikTokHost(Domain(url));
    }
    static bool IsTikTokHost(string h){
        return h=="www.tiktok.com"||h=="m.tiktok.com"||h=="tiktok.com";
    }
    // TikTok's desktop sidebar loads late and grew a 390px page to 492px.
    // Use the physical width from navigation start, never zoom after first paint.
    static int ViewportWidth(string url,string mode){
        if(mode=="desktop")return 1024;
        return mode=="hybrid"&&UsesWideHybrid(url)?W:390;
    }
    // The automatic layout for ordinary websites needs viewport and touch,
    // not a different browser identity. Explicit mobile profiles still opt in.
    static bool MobileAgent(string url,string mode){
        if(mode!="mobile")return false;
        string selected;
        return Catalog.Match(url)!=Catalog.Browser||
            (Catalog.prefs.deviceModes.TryGetValue(Domain(url),out selected)&&selected=="mobile");
    }
    static bool DeviceChanged(DeviceState state,string url){
        string mode=SiteDevice(url);
        return state.mode!=mode||state.mobileAgent!=MobileAgent(url,mode)||state.width!=ViewportWidth(url,mode);
    }
    static string SiteDevice(string url){
        string mode;
        return Catalog.prefs.deviceModes.TryGetValue(Domain(url),out mode)&&IsDevice(mode)?mode:DefaultDevice(url);
    }
    static string DeviceName(string mode){
        return mode=="desktop"?Tr("Для ПК","Desktop"):mode=="hybrid"?Tr("Гибридная","Hybrid"):Tr("Мобильная","Mobile");
    }
    // Keep authored responsive viewports; correct missing or fixed PC widths on phones.
    const string PhoneViewport=@"(()=>{
        if(window!==window.top||!['https:','about:','data:'].includes(location.protocol))return;
        document.addEventListener('DOMContentLoaded',()=>{
            const head=document.head;
            if(!head)return;
            // SPAs can replace or insert viewport tags after we have shown the page.
            // Observe metadata only. Never rescale the body or touch pinch zoom.
            const selector='meta[name=viewport i]';
            let burst=0,since=performance.now(),paused=false;
            const update=()=>{
                if(paused)return;
                const tags=[...head.querySelectorAll(selector)];
                if(!tags.length){
                    const v=document.createElement('meta');
                    v.name='viewport';tags.push(v);
                }
                for(const v of tags){
                    const src=v.content||'';
                    const width=/(?:^|[,;\s])width\s*=\s*([^,;\s]+)/ig;
                    const values=[...src.matchAll(width)];
                    if(values.length&&values.every(m=>/^device-width$/i.test(m[1])))continue;
                    // Bound fights with pages that continuously restore a desktop width.
                    const now=performance.now();
                    if(now-since>1000){since=now;burst=0;}
                    if(++burst>8){paused=true;watch.disconnect();return;}
                    const keep=src.split(/[,;]/).map(x=>x.trim()).filter(x=>
                        /^(viewport-fit|interactive-widget|user-scalable|minimum-scale|maximum-scale)\s*=/i.test(x));
                    v.content=['width=device-width','initial-scale=1',...keep].join(', ');
                    if(!v.parentNode)head.appendChild(v);
                }
            };
            const watch=new MutationObserver(records=>{
                if(records.some(r=>r.type==='attributes'?
                    (r.target.matches(selector)||r.oldValue?.toLowerCase()==='viewport'):
                    [...r.addedNodes,...r.removedNodes].some(n=>n.matches?.(selector))))update();
            });
            watch.observe(head,{childList:true,subtree:true,attributes:true,attributeOldValue:true,attributeFilter:['name','content']});
            update();
        },{once:true});
    })()";
    async Task<bool> PrepareDevice(WebView2 v,string url,bool refreshMetrics=false){
        var d=DeviceFor(v);
        int request=++d.ticket;
        if(!await d.gate.WaitAsync(950))return false;
        try{
            if(v.IsDisposed||IsDisposed||request!=d.ticket)return false;
            var c=v.CoreWebView2;
            string target=SiteDevice(url);
            int h=v.Height;
            int width=ViewportWidth(url,target);
            bool mobileAgent=MobileAgent(url,target);
            if(!refreshMetrics&&d.mode==target&&d.mobileAgent==mobileAgent&&d.height==h&&d.width==width)return true;
            bool touch=target!="desktop";
            double dpr=W/(double)width;
            if(d.mode!=target||d.mobileAgent!=mobileAgent){
                if(mobileAgent){
                    if(d.major==null){
                        var match=System.Text.RegularExpressions.Regex.Match(c.Settings.UserAgent,@"Chrome/(\d+)");
                        if(!match.Success)throw new InvalidOperationException("No Chromium version");
                        d.major=match.Groups[1].Value;
                    }
                    var ua="Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/"+d.major+".0.0.0 Mobile Safari/537.36";
                    await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride",json.Serialize(new{
                        userAgent=ua,platform="Linux armv8l",userAgentMetadata=new{
                            brands=new[]{new{brand="Chromium",version=d.major}},platform="Android",platformVersion="10.0.0",
                            architecture="",model="",mobile=true}})),1100);
                }else if(d.mobileAgent)await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride",json.Serialize(new{userAgent=""})),1100);
                d.mobileAgent=mobileAgent;
                await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled",
                    json.Serialize(new{enabled=touch,maxTouchPoints=touch?5:1})),1100);
                if(touch&&d.viewportScript==null)d.viewportScript=await Bounded(c.AddScriptToExecuteOnDocumentCreatedAsync(PhoneViewport),1100);
                if(!touch&&d.viewportScript!=null){
                    c.RemoveScriptToExecuteOnDocumentCreated(d.viewportScript);d.viewportScript=null;
                }
            }
            // In hybrid mode desktop layout rules prevent Chromium from expanding the
            // visual viewport to fit a late-loading desktop sidebar. Keep touch and narrow size.
            // Keep the 512px host surface in physical pixels: both frame paths and pointer use it.
            await Bounded(c.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",json.Serialize(new{
                width,height=(int)Math.Round(h/dpr),deviceScaleFactor=dpr,mobile=target=="mobile",scale=dpr,dontSetVisibleSize=true,
                screenWidth=width,screenHeight=(int)Math.Round((H-Bar)/dpr)})),1100);
            if(d.mode!=target)d.ResetFeed();
            d.mode=target;d.height=h;d.width=width;
            if(v==web)mobile=touch;
            Log("device="+target+" viewport="+width+"x"+Math.Round(h/dpr));
            return request==d.ticket;
        }catch(Exception e){
            d.mode=null;
            Log("device error "+e.GetType().Name);
            if(!IsDisposed&&v==web&&!v.IsDisposed)Hint(Tr("Версия сайта недоступна","Site mode unavailable"));
            return false;
        }finally{d.gate.Release();}
    }
    void ResizePage(int height){
        web.Bounds=new Rectangle(0,0,W,height);
        if(!fixture&&web.CoreWebView2!=null&&PublicHost(web.CoreWebView2.Source)!=null)
            _=PrepareDevice(web,web.CoreWebView2.Source);
    }
    async Task OpenSite(WebView2 v,string url){
        if(!CanNavigate(url))return;
        if(await PrepareDevice(v,url)&&!IsDisposed&&v==web&&!v.IsDisposed&&CanNavigate(url)){
            var d=DeviceFor(v);
            d.manualStore=StoreBit(url)==0?null:new Uri(url).AbsoluteUri;
            d.manualAt=ms;
            v.CoreWebView2.Navigate(url);
        }else if(!IsDisposed&&v==web&&!v.IsDisposed&&DeviceFor(v).mode==null){
            Interrupt(Tr("Версия недоступна","Version unavailable"),false);
        }
    }
    string deviceUrl;
    static readonly string[] DeviceChoices={"mobile","hybrid","desktop","auto"};
    void DevicePanel(Graphics g){
        Line(g,Tr("Версия сайта","Site mode"),22,74,465,68,40,ink,true);
        Line(g,Domain(deviceUrl),26,145,460,45,21,muted);
        string selected;
        if(!Catalog.prefs.deviceModes.TryGetValue(Domain(deviceUrl),out selected))selected="auto";
        string[] notes={Tr("Как на телефоне с Android","Like an Android phone"),Tr("Версия для ПК на узком экране","Desktop site on a narrow screen"),Tr("Широкая страница без касаний","Wide layout without touch"),Tr("По умолчанию: ","Default: ")+DeviceName(DefaultDevice(deviceUrl)).ToLowerInvariant()};
        for(int i=0;i<4;i++){
            int y=215+i*110;bool on=selected==DeviceChoices[i];
            if(on)Round(g,paper,22,y,468,102,18);
            string label=i==3?Tr("Автоматически","Automatic"):DeviceName(DeviceChoices[i]);
            Line(g,label,41,y+8,371,45,25,on?accent:ink,on);
            Line(g,notes[i],41,y+51,401,36,19,muted);
            if(on)using(var pen=new Pen(accent,3.8f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
                g.DrawLines(pen,new[]{new Point(440,y+48),new Point(449,y+57),new Point(466,y+38)});
        }
        if(IsTikTokHost(Domain(deviceUrl))&&!Private)
            Row(g,866,Tr("Скрывать установку TikTok","Hide TikTok install prompt"),Catalog.prefs.closeTikTokOffer?Tr("Вкл","On"):Tr("Выкл","Off"),Catalog.prefs.closeTikTokOffer);
        Rule(g,685);
        if(FeedHelp()){
            Line(g,Tr("TikTok предлагает приложение.","TikTok suggests its app."),26,700,459,44,21,ink,true);
            Line(g,Tr("Можно попробовать гибридную версию.","Try hybrid mode."),26,744,459,44,21,muted);
            Line(g,DeviceFor(web).canRefresh?Tr("Смена перезагрузит страницу.","Changing this reloads the page."):Tr("Смена — при следующем открытии.","Applies on next open."),26,788,459,44,21,muted);
            return;
        }
        Line(g,Private?Tr("Выйди из приватной вкладки для смены.","Exit private mode to change this."):Tr("Выбор сохранится для этого сайта.","Your choice is saved for this site."),26,708,459,44,21,muted);
        if(DeviceFor(web).canRefresh){
            Line(g,Tr("Страница перезагрузится.","The page will reload."),26,752,459,44,21,muted);
            Line(g,Tr("Несохранённый текст может исчезнуть.","Unsaved text may be lost."),26,796,465,42,20,muted);
        }else Line(g,Tr("Изменится при следующем открытии.","Takes effect the next time you open it."),26,752,459,44,21,muted);
    }
    async Task ChooseDevice(int index){
        if(Private){Hint(Tr("Настрой версию в обычной вкладке","Set site mode in a regular tab"));return;}
        var v=web;
        string url=deviceUrl,host=PublicHost(url);
        if(host==null||v.CoreWebView2.Source!=url||!Trusted(url)||!success||!settled){CancelPanel();return;}
        string before=SiteDevice(url);
        var map=Catalog.prefs.deviceModes;
        string old;map.TryGetValue(host,out old);
        string choice=DeviceChoices[index];
        if(choice=="auto")map.Remove(host);
        else if(old!=null||map.Count<128)map[host]=choice;
        else{Hint(Tr("Сбрось режим другого сайта","Reset another site's mode first"));return;}
        if(!Catalog.Save()){
            if(old==null)map.Remove(host);else map[host]=old;
            Hint(Tr("Не удалось сохранить выбор","Could not save your choice"));return;
        }
        ReturnPage();
        if(before==SiteDevice(url))return;
        if(!DeviceFor(v).canRefresh){Hint(Tr("Применится при новом открытии","Applies next time you open it"));return;}
        if(await PrepareDevice(v,url)&&!IsDisposed&&v==web&&!v.IsDisposed&&v.CoreWebView2.Source==url&&DeviceFor(v).canRefresh)
            v.Reload();
    }

    static int PolicyTest(){
        var allow=new[]{"https://example.org/","https://a.b.example.org/q","HTTPS://EXAMPLE.ORG:443/"};
        var deny=new[]{"https://example.org/\r\nextra","https://example.org\\test","https://localhost.local/","https://x.internal/","https://x.lan/","http://example.org/","https://example.org@bad.example/","https://example.org:444/","file:///test","javascript:void(0)","data:,x","https://localhost/","https://127.0.0.1/","https://[::1]/","https://a.local/"};
        if(allow.Any(u=>PublicHost(u)==null)||deny.Any(u=>PublicHost(u)!=null))return 4;
        Console.WriteLine("PASS "+(allow.Length+deny.Length)+" DNS/HTTPS policy checks");
        return 0;
    }
}
