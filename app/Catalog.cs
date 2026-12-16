using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using System.Drawing;

internal sealed partial class Phone {
    internal sealed class DeckSite {
        public int schemaVersion=1;
        public string id,name,url,color="#305083",icon="letter";
        public bool mobile=true,fit=true,hideScrollbars=true,wrapText=false;
        public double zoom=1.28,scroll=1.0;
        public int frameLimit=32;
        public string controls="normal",deviceMode="",artFit="auto";
        public bool Valid(){
            if(schemaVersion!=1||!Regex.IsMatch(id??"",@"\A[a-z0-9][a-z0-9_-]{0,31}\z")||id=="browser"||id.StartsWith("tab-",StringComparison.Ordinal)||
                !GoodName(name)||url==null||url.Length>2048||PublicHost(url)==null||
                !Regex.IsMatch(color??"",@"\A#[0-9A-Fa-f]{6}\z")||
                !new[]{"globe","letter","play","paper","note"}.Contains(icon))return false;
            return (artFit=="auto"||artFit=="cover"||artFit=="logo")&&(deviceMode==""||IsDevice(deviceMode)) && zoom>=1 && zoom<=1.6 && scroll>=0.5 && scroll<=2 && frameLimit>=10&&frameLimit<=60 &&
                   (controls=="normal"||controls=="feed");
        }
    }
    internal sealed class Saved {
        public string id,url;
        public int y;
    }
    internal sealed class Preferences {
        public List<DeckSite> pins=new List<DeckSite>();
        public List<string> hidden=new List<string>();
        public List<string> order=new List<string>();
        public List<Saved> tabs=new List<Saved>();
        public string active;
        public Dictionary<string,string> deviceModes=new Dictionary<string,string>();
        public Dictionary<string,string> artwork=new Dictionary<string,string>();
        public bool restore=false,block=true,multi=true,light=false;
        // The unpacked extension ID is assigned by the runtime. Never adopt
        // unrelated extensions just because their display name looks similar.
        public string liteId,liteVersion;
        public int memory=1, mouse=100, stick=100;
        public bool askShortcuts=true, closeTikTokOffer=true;
        public bool rightBack=false;
        public int contextVersion;
        public int uiLanguage=0,initialLayout=2; // layout: 2 follows UI, 0 EN, 1 RU
        public int layoutVersion;
        public bool telegramPaletteChosen;
    }
    internal static bool GoodName(string t){return !string.IsNullOrWhiteSpace(t)&&t.Length<=20&&t.Any(char.IsLetterOrDigit)&&!Regex.IsMatch(t,@"[\p{C}]");}
    static string Domain(string url){return PublicHost(url)??"";}
    internal static string CleanLink(string value){
        if(string.IsNullOrEmpty(Domain(value))||value.Length>2048)return null;
        var u=new Uri(value);
        return u.GetLeftPart(UriPartial.Path);
    }
    static string ParseAddress(string value){
        string v=(value??"").Trim();
        if(v.IndexOf('@')>=0&&!v.Contains("://"))return null;
        if(v.Length<1||v.Length>8192||v.Any(char.IsControl))return null;
        if(!v.Contains(".")||v.Contains(" "))return v.Contains("://")||v.Contains(":")?null:"https://www.google.com/search?q="+Uri.EscapeDataString(v);
        if(!v.Contains("://"))v="https://"+v;
        return PublicHost(v)==null?null:new Uri(v).AbsoluteUri;
    }
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int DeckUseRgba();
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int DeckIndex();
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int DeckCapacity();
    [DllImport("iFruitDeck.dll",ExactSpelling=true)]
    static extern int DeckPublishV2(byte[] names,int size,byte[] atlas,int length,byte[] pictures,int packed);
    [DllImport("iFruitDeck.dll",ExactSpelling=true)]
    static extern int DeckUpdateTileV2(int slot,byte[] identity,int identityLength,byte[] atlas,int length,byte[] png,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetUserDefaultLocaleName(StringBuilder name,int length);
    // Same priority as VODKA's kernel and XPackage locale providers.
    static bool GameLanguage(){
        try{
            var tag=(Environment.GetEnvironmentVariable("LARP_GAME_LANGUAGE")??"").Trim().Replace('_','-').ToLowerInvariant();
            if(tag==""||tag=="auto"||tag=="default"||tag=="system"){
                var value=new StringBuilder(85);
                if(GetUserDefaultLocaleName(value,85)<=1)return false;
                tag=value.ToString().ToLowerInvariant();
            }
            return tag=="ru"||Regex.IsMatch(tag,@"^ru-[a-z]{2}$");
        }catch(Exception){return false;}
    }
    static readonly bool gameRussian=GameLanguage();
    static bool Russian {get{return Catalog.prefs.uiLanguage==1||Catalog.prefs.uiLanguage==0&&gameRussian;}}
    static string Tr(string ru,string en){return Russian?ru:en;}
    internal static class Catalog {
        public static readonly DeckSite Browser=new DeckSite{id="browser",name="Browser",icon="globe",color="#155FC2",url=""};
        public static readonly List<DeckSite> sites=new List<DeckSite>();
        static readonly HashSet<string> explicitProfileArt=new HashSet<string>();
        public static readonly List<DeckSite> icons=new List<DeckSite>();
        public static Preferences prefs=new Preferences();
        static JavaScriptSerializer serializer=new JavaScriptSerializer{MaxJsonLength=131072,RecursionLimit=10};
        static string prefsPath;
        static bool native,sharedPixels;
        public static bool NativeHome {get{return native;}}
        // Test session is opt-in, local, with no access to the owner's prefs or cookies.
        internal static bool Isolated;
        internal static string TestRoot;
        public static bool QA;
        static readonly object gate=new object();
        internal static DeckSite Decode(string json){
            var obj=serializer.DeserializeObject(json) as Dictionary<string,object>;
            if(obj==null||!obj.ContainsKey("schemaVersion")||!(obj["schemaVersion"] is int))return null;
            foreach(var pair in obj){
                var field=typeof(DeckSite).GetField(pair.Key);
                if(field==null||pair.Value==null)return null;
                if(field.FieldType==typeof(double)){
                    if(!(pair.Value is int||pair.Value is decimal||pair.Value is double))return null;
                }else if(field.FieldType!=pair.Value.GetType())return null;
            }
            var p=serializer.ConvertToType<DeckSite>(obj);
            return p.Valid()?p:null;
        }
        internal static void Init(bool embedded){
            lock(gate){
                if(prefsPath!=null)return;
                native=embedded;
                sharedPixels=embedded && DeckUseRgba()!=0;
                QA=!embedded||Environment.GetEnvironmentVariable("PD_QA_PROFILE")=="1";
                string root=QA?Path.Combine(Environment.CurrentDirectory,"deck-test"):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"iFruitDeck");
                string folder=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Phone).Assembly.Location),"..","Profiles"));
                if(!embedded && Environment.GetEnvironmentVariable("DECK_TEST_PROFILES")!=null)folder=Environment.GetEnvironmentVariable("DECK_TEST_PROFILES");
                var probe=Path.Combine(Path.GetDirectoryName(typeof(Phone).Assembly.Location),"Q5.test");
                if(embedded && File.Exists(probe) && new FileInfo(probe).Length==0){
                    Isolated=true;
                    TestRoot=root=Path.Combine(Path.GetTempPath(),"ifd-test-"+Guid.NewGuid().ToString("N"));
                }
                prefsPath=Path.Combine(root,"settings.json");
                try{
                    if(File.Exists(prefsPath)&&new FileInfo(prefsPath).Length<=131072){
                        var p=serializer.Deserialize<Preferences>(File.ReadAllText(prefsPath));
                        if(p!=null && p.pins!=null&&p.order!=null&&p.hidden!=null&&p.tabs!=null&&p.memory>=0&&p.memory<=3)prefs=p;
                    }
                }catch(Exception){Console.Error.WriteLine("Deck: invalid settings; defaults active");}
                if(prefs.uiLanguage<0||prefs.uiLanguage>2)prefs.uiLanguage=0;
                // Old settings always serialized the English default (0), even
                // if the keyboard preference was never touched.
                if(prefs.layoutVersion==0&&prefs.initialLayout==0)prefs.initialLayout=2;
                if(prefs.initialLayout<0||prefs.initialLayout>2)prefs.initialLayout=2;
                prefs.layoutVersion=1;
                if(prefs.contextVersion==0){prefs.rightBack=false;prefs.contextVersion=1;}
                prefs.deviceModes=(prefs.deviceModes??new Dictionary<string,string>())
                    .Where(e=>e.Key.Length>0&&e.Key.Length<=253&&IsDevice(e.Value)&&PublicHost("https://"+e.Key+"/")==e.Key)
                    .Take(128).ToDictionary(e=>e.Key,e=>e.Value,StringComparer.Ordinal);
                foreach(var n in new[]{"mouse","stick"}){
                    var v=n=="stick"?prefs.stick:prefs.mouse;
                    if(v<20||v>300||v%20!=0){if(n=="stick")prefs.stick=100;else prefs.mouse=100;}
                }
                prefs.pins=prefs.pins.Where(p=>p!=null&&p.Valid()).Take(32).ToList();
                // Do not rewrite the saved pin. Legacy auto colors are resolved
                // for display only; an explicitly saved palette always wins.
                prefs.artwork=(prefs.artwork??new Dictionary<string,string>()).Where(e=>prefs.pins.Any(q=>q.id==e.Key)&&
                    Regex.IsMatch(e.Value??"",@"\A(site|letter|local-[a-f0-9]{64})\z")).ToDictionary(e=>e.Key,e=>e.Value);
                prefs.tabs=prefs.tabs.Where(t=>t!=null&&t.id!=null&&t.id.Length<=42&&CleanLink(t.url)!=null).Take(12).ToList();
                try{
                    if(Directory.Exists(folder))foreach(var path in Directory.EnumerateFiles(folder,"*.json").OrderBy(p=>p,StringComparer.Ordinal).Take(32)){
                        try{
                            var info=new FileInfo(path);
                            if(info.Length>8192||info.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                        string profileJson=File.ReadAllText(path);
                        var obj=Decode(profileJson);
                            if(obj==null||!obj.Valid()||sites.Any(p=>p.id==obj.id))throw new FormatException();
                        sites.Add(obj);
                        if(((Dictionary<string,object>)serializer.DeserializeObject(profileJson)).ContainsKey("icon"))
                            explicitProfileArt.Add(obj.id);
                        }catch(Exception){Console.Error.WriteLine("Deck: ignored invalid profile");}
                    }
                }catch(IOException){}catch(UnauthorizedAccessException){}
                SetSpeed();Publish();
            }
        }
        // Keep only normalized artwork. No URL, referrer, original filename or WebView profile.
        static string Hash(byte[] bytes){
            using(var h=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte[]> cache=
            new System.Collections.Concurrent.ConcurrentDictionary<string,byte[]>();
        static readonly object disk=new object();
        static int cacheEpoch;
        static string CacheDir{get{return Path.Combine(Path.GetDirectoryName(prefsPath),"Icons-v2");}}
        static string HostKey(string host){return "web-"+Hash(Encoding.UTF8.GetBytes(host));}
        static string PathFor(string key){return Path.Combine(CacheDir,key+".png");}
        internal static int Epoch{get{return System.Threading.Volatile.Read(ref cacheEpoch);}}
        internal static byte[] LoadJpeg(FileInfo file){
            using(var src=file.OpenRead()){
                if(src.ReadByte()!=255||src.ReadByte()!=216)return null;
                src.Position=0;
                using(var im=Image.FromStream(src,false,true)){
                    if(im.RawFormat.Guid!=System.Drawing.Imaging.ImageFormat.Jpeg.Guid||
                       im.Width<1||im.Height<1||im.Width>8192||im.Height>8192||
                       (long)im.Width*im.Height>16777216)return null;
                    if(im.PropertyIdList.Contains(0x112)){
                        var tag=im.GetPropertyItem(0x112).Value;
                        int o=tag.Length>=2?BitConverter.ToUInt16(tag,0):0;
                        if(o>=2&&o<=8)im.RotateFlip((RotateFlipType)new[]{0,0,4,2,6,5,1,7,3}[o]);
                    }
                    using(var result=new Bitmap(256,256))
                    using(var bytes=new MemoryStream()){
                        using(var g=Graphics.FromImage(result))
                        using(var edges=new System.Drawing.Imaging.ImageAttributes()){
                            edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                            g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            double scale=256d/Math.Max(im.Width,im.Height);
                            int w=Math.Max(1,(int)Math.Round(im.Width*scale)),h=Math.Max(1,(int)Math.Round(im.Height*scale));
                            g.DrawImage(im,new Rectangle((256-w)/2,(256-h)/2,w,h),0,0,im.Width,im.Height,GraphicsUnit.Pixel,edges);
                        }
                        result.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
                        return bytes.ToArray();
                    }
                }
            }
        }
        internal static byte[] NormalizeIcon(Stream input){
            using(var ms=new MemoryStream()){
                byte[] buf=new byte[8192];
                int n;
                while((n=input.Read(buf,0,buf.Length))>0){
                    if(ms.Length+n>2097152)return null;
                    ms.Write(buf,0,n);
                }
                var b=ms.ToArray();
                if(b.Length<45||BitConverter.ToString(b,0,16)!="89-50-4E-47-0D-0A-1A-0A-00-00-00-0D-49-48-44-52"||
                   BitConverter.ToString(b,b.Length-12,12)!="00-00-00-00-49-45-4E-44-AE-42-60-82")return null;
                for(int i=16;i<=20;i+=4){
                    int side=(b[i+2]<<8)|b[i+3];
                    if(b[i]!=0||b[i+1]!=0||side<8||side>4096)return null;
                }
                ms.Position=0;
                using(var im=Image.FromStream(ms,false,true))
                using(var thumbnail=new Bitmap(256,256)){
                    using(var g=Graphics.FromImage(thumbnail)){
                        g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        float k=256f/Math.Max(im.Width,im.Height);
                        if(im.Width==256&&im.Height==256)g.DrawImageUnscaled(im,0,0);
                        else using(var edges=new System.Drawing.Imaging.ImageAttributes()){
                            edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                            g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            int w=(int)Math.Round(im.Width*k),h=(int)Math.Round(im.Height*k);
                            g.DrawImage(im,new Rectangle((256-w)/2,(256-h)/2,w,h),0,0,im.Width,im.Height,GraphicsUnit.Pixel,edges);
                        }
                    }
                    int visible=0;
                    for(int y=0;y<256;y+=8)for(int x=0;x<256;x+=8)if(thumbnail.GetPixel(x,y).A>32)visible++;
                    if(visible<12)return null;
                    using(var result=new MemoryStream()){
                        thumbnail.Save(result,System.Drawing.Imaging.ImageFormat.Png);
                        return result.ToArray();
                    }
                }
            }
        }
        static byte[] Cached(string key){
            byte[] data;
            // A disk write for one site must not stall existing badges.
            if(cache.TryGetValue(key,out data))return data;
            lock(disk){
                if(cache.TryGetValue(key,out data))return data;
                try{
                    var f=new FileInfo(PathFor(key));
                    if(f.Exists&&f.Length<=327680&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                        using(var stream=f.OpenRead())data=NormalizeIcon(stream);
                    }
                }catch(Exception){data=null;}
                if(cache.Count>=256)cache.Clear();
                return cache[key]=data;
            }
        }
        static bool Store(string key,byte[] data,int epoch){
            if(data==null)return false;
            lock(disk){
                if(epoch!=cacheEpoch)return false;
                byte[] before;
                if(cache.TryGetValue(key,out before)&&before!=null&&before.SequenceEqual(data))return true;
                string path=PathFor(key),tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    if(!Isolated){
                        if(Directory.CreateDirectory(CacheDir).Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
                        using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(data,0,data.Length);
                        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                    }
                    if(cache.Count>=256)cache.Clear();
                    cache[key]=data;
                    return true;
                }catch(Exception){try{File.Delete(tmp);}catch(Exception){}return false;}
            }
        }
        internal static string StoreLocal(byte[] data){
            if(data==null)return null;
            var key="local-"+Hash(data);
            return Store(key,data,Epoch)?key:null;
        }
        // Worker only. No WebView, Forms or mutable profile access here.
        internal static bool UpdateSite(string host,byte[] data,int epoch,int quality=16){
            if(data==null||quality<1||quality>8193)return false;
            var key=HostKey(host);
            lock(disk){
                if(epoch!=Epoch)return false;
                var prior=Cached(key);
                // Older caches contain scaled PNGs only. Their 256px container
                // is not evidence that the actual source was high resolution.
                var info=PathFor(key)+".quality";int rank=0;
                if(prior!=null){
                    rank=16;
                    try{
                        var fi=new FileInfo(info);
                        if(!Isolated&&fi.Exists&&fi.Length<96&&!fi.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                            string[] parts=File.ReadAllText(info).Split(':');int n;
                            if(parts.Length==2&&parts[1]==Hash(prior)&&int.TryParse(parts[0],out n)&&n>=1&&n<=8193)rank=n;
                        }
                    }catch(Exception){}
                    if(quality<rank)return false;
                }
                bool same=prior!=null&&prior.SequenceEqual(data);
                if(same&&rank==quality)return false;
                if(!Store(key,data,epoch))return false;
                if(!Isolated){
                    string tmp=info+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{
                        File.WriteAllText(tmp,quality+":"+Hash(data));
                        if(File.Exists(info))File.Replace(tmp,info,null);else File.Move(tmp,info);
                    }catch(Exception){try{File.Delete(tmp);}catch(Exception){}}
                }
                if(same)return false;
            }
            var targets=new List<Tuple<int,DeckSite,Rendered>>();
            lock(gate){
                if(!native||epoch!=Epoch)return true;
                for(int i=1;i<icons.Count;i++){
                    var site=icons[i];Rendered old;
                    if(Domain(site.url)==host&&rendered.TryGetValue(site.id,out old)&&old.siteArt)
                        targets.Add(Tuple.Create(i,site,old));
                }
            }
            if(targets.Count==0)return true;
            using(var bytes=new MemoryStream(data,false))
            using(var image=Image.FromStream(bytes,false,true)){
                string fingerprint=Hash(data);
                foreach(var target in targets){
                    int slot=target.Item1;var p=target.Item2;var old=target.Item3;
                    string visual=VisualKey(p,"letter",fingerprint,true);
                    if(visual==old.key)continue;
                    var frame=Bake(p,"letter",image,visual,true);
                    byte[] identity=new byte[57];
                    Encoding.ASCII.GetBytes(p.id,0,p.id.Length,identity,0);
                    Encoding.ASCII.GetBytes(old.token,0,old.token.Length,identity,33);
                    Encoding.ASCII.GetBytes(frame.token,0,frame.token.Length,identity,45);
                    lock(gate){
                        byte[] current;Rendered actual;
                        if(epoch!=Epoch||!cache.TryGetValue(key,out current)||!ReferenceEquals(current,data))return false;
                        if(slot>=icons.Count||icons[slot]!=p||!rendered.TryGetValue(p.id,out actual)||actual!=old)continue;
                        if(DeckUpdateTileV2(slot,identity,identity.Length,frame.atlas,frame.atlas.Length,frame.png,frame.png.Length)==1)
                            rendered[p.id]=frame;
                    }
                }
            }
            return true;
        }
        internal static void ClearIcons(){
            lock(disk){
                System.Threading.Interlocked.Increment(ref cacheEpoch);
                cache.Clear();
                if(!Isolated&&Directory.Exists(CacheDir)&&!new DirectoryInfo(CacheDir).Attributes.HasFlag(FileAttributes.ReparsePoint)){
                    foreach(string path in Directory.EnumerateFiles(CacheDir,"web-*.png*"))
                        if(Regex.IsMatch(Path.GetFileName(path),@"\Aweb-[a-f0-9]{64}\.png(\.quality)?\z"))File.Delete(path);
                }
            }
            Publish();
        }
        internal static string Preference(DeckSite site){
            string value;
            return prefs.artwork.TryGetValue(site.id,out value)?value:"auto";
        }
        internal static DeckSite TabIcon(string url,string key){
            string host=Domain(url);
            if(host=="")return Browser;
            var options=icons.Skip(1).Concat(sites).Where(q=>Domain(q.url)==host).ToList();
            return options.FirstOrDefault(q=>q.id==key)??options.FirstOrDefault(q=>q.url==CleanLink(url))??
                options.FirstOrDefault()??new DeckSite{id="tab-auto",url=url,name=host.Split('.').FirstOrDefault(t=>t!="www")??host,color="#275B99"};
        }
        // A decoded icon is confined to the drawing thread and follows its cache entry.
        [ThreadStatic] static System.Runtime.CompilerServices.ConditionalWeakTable<byte[],Mark> decoded;
        internal sealed class Mark {
            public string symbol;
            public Bitmap image;
            bool? opaque;
            public bool Covers(string fit){
                if(image==null||fit=="logo")return false;
                if(fit=="cover")return true;
                if(!opaque.HasValue)opaque=Atlas.Cover(image,"auto");
                return opaque.Value;
            }
            public string fingerprint;
        }
        [ThreadStatic] static Mark playDisc;
        static Mark StockBadge(string host,string fit){
            switch(host){
                case "youtube.com": case "www.youtube.com": case "m.youtube.com": case "youtu.be":break;
                default:return null;
            }
            if(fit=="logo")return new Mark{symbol="play",fingerprint="builtin:yt-logo"};
            return playDisc??(playDisc=new Mark{symbol="letter",fingerprint="builtin:yt-disc-full",image=Atlas.PlayBadge()});
        }
        internal static Mark Resolve(DeckSite p,string choice=null,byte[] preview=null){
            if(p==Browser)return new Mark{symbol="globe"};
            var host=Domain(p.url);
            var profile=sites.FirstOrDefault(q=>q.id==p.id&&Domain(q.url)==host)??sites.FirstOrDefault(q=>Domain(q.url)==host);
            var mode=choice??Preference(p);
            if(mode=="letter")return new Mark{symbol="letter"};
            if(mode=="auto"&&preview==null&&(profile==null||profile.id=="youtube"||!explicitProfileArt.Contains(profile.id))){
                if(profile!=null && profile.id=="youtube" && p.color=="#D40D28" && p.id=="youtube")
                    return new Mark{symbol="play",fingerprint="builtin:yt-disc"};
                var stock=StockBadge(host,p.artFit);
                if(stock!=null)return stock;
            }
            byte[] data=preview;
            if(data==null&&mode.StartsWith("local-",StringComparison.Ordinal))data=Cached(mode);
            string symbol=profile!=null?profile.icon:p.icon;
            if(data==null&&mode!="site"&&(symbol!="letter"||profile!=null&&explicitProfileArt.Contains(profile.id)))return new Mark{symbol=symbol};
            if(data==null&&host!="")data=Cached(HostKey(host));
            if(data!=null)try{
                if(decoded==null)decoded=new System.Runtime.CompilerServices.ConditionalWeakTable<byte[],Mark>();
                return decoded.GetValue(data,png=>{
                    using(var bytes=new MemoryStream(png,false))
                    using(var im=Image.FromStream(bytes,false,true))
                        return new Mark{symbol="letter",image=new Bitmap(im),fingerprint=Hash(png)};
                });
            }catch(Exception){}
            return new Mark{symbol=symbol};
        }
        // The small native ABI carries a generated token, never a site or user path.
        sealed class Rendered {
            public string key,token;
            public byte[] atlas,png;
            public bool siteArt;
        }
        static Dictionary<string,Rendered> rendered=new Dictionary<string,Rendered>();
        static int token;
        static string VisualKey(DeckSite p,string symbol,string fingerprint,bool siteArt){
            return (Russian?"ru":"en")+"\n"+p.artFit+"\n"+p.name+"\n"+p.color+"\n"+symbol+"\n"+fingerprint+"\n"+siteArt;
        }
        static Rendered Bake(DeckSite site,string symbol,Image image,string key,bool siteArt){
            bool cover=Atlas.Cover(image,site.artFit);
            var frame=new Rendered{key=key,siteArt=siteArt,atlas=Atlas.Make(site.name,symbol,site.color,image,cover,Russian),token=symbol,png=new byte[0]};
            if(sharedPixels)frame.png=Atlas.NativePng(symbol,site.name,site.color,image,cover,true);
            if(!new[]{"globe#155FC2","paper#30A4DE","note#0D0E19","play#D40D28"}.Contains(symbol+site.color)){
                if(!sharedPixels)frame.png=Atlas.NativePng(symbol,site.name,site.color,image,cover);
                frame.token=(cover?Atlas.Signature(image):site.color.Substring(1).ToLowerInvariant())+(System.Threading.Interlocked.Increment(ref token)&0xfffff).ToString("x5");
            }
            return frame;
        }
        static Rendered Render(DeckSite site){
            var art=Resolve(site);
            string mode=Preference(site);
            bool siteArt=site!=Browser&&!(art.fingerprint??"").StartsWith("builtin:",StringComparison.Ordinal)&&(mode=="site"||(mode=="auto"&&art.symbol=="letter"&&
                !sites.Any(q=>Domain(q.url)==Domain(site.url)&&explicitProfileArt.Contains(q.id))));
            string key=VisualKey(site,art.symbol,art.fingerprint,siteArt);
            Rendered old;
            if(rendered.TryGetValue(site.id,out old)&&old.key==key)return old;
            return Bake(site,art.symbol,art.image,key,siteArt);
        }
        public static int Capacity {get{return native?Math.Max(1,Math.Min(6,DeckCapacity())):6;}}
        static DeckSite DisplayPin(DeckSite pin){
            if(pin.id!="telegram"||pin.icon!="paper"||Domain(pin.url)!="web.telegram.org"||
               prefs.telegramPaletteChosen||Preference(pin)!="auto"||
               !(pin.color=="#147CBE"||pin.color=="#275B99"))return pin;
            var shown=serializer.Deserialize<DeckSite>(serializer.Serialize(pin));
            shown.color="#30A4DE";
            return shown;
        }
        // Only the built-in browser has a translated title. Brand names
        // are identical in both locales. Never translate a saved user label.
        static void SetBuiltinTitle(){
            string title=Tr("Браузер","Browser");
            if(Browser.name==title)return;
            Browser.name=title;
            rendered.Remove(Browser.id);
        }
        public static void Publish(){
            lock(gate){
            SetBuiltinTitle();
            var next=new List<DeckSite>{Browser};
            var all=prefs.pins.Select(DisplayPin).Concat(sites).GroupBy(p=>p.id).Select(g=>g.First()).Where(p=>!prefs.hidden.Contains(p.id)).ToList();
            foreach(var name in prefs.order){var p=all.FirstOrDefault(q=>q.id==name);if(p!=null&&next.Count<6){next.Add(p);all.Remove(p);}}
            next.AddRange(all.Take(6-next.Count));
            if(native){
                var frames=next.ToDictionary(p=>p.id,Render);
                if(next.Count==icons.Count&&next.Select(q=>q.id).SequenceEqual(icons.Select(q=>q.id))&&
                    next.All(q=>rendered.ContainsKey(q.id)&&frames[q.id]==rendered[q.id])){
                    icons.Clear();icons.AddRange(next);return;
                }
                byte[] tiles=new byte[next.Count*754176];
                var names=new byte[126*next.Count];
                using(var stream=new MemoryStream())
                using(var writer=new BinaryWriter(stream)){
                for(int i=0;i<next.Count;i++){
                    var p=next[i];var frame=frames[p.id];
                    Buffer.BlockCopy(frame.atlas,0,tiles,i*754176,754176);
                    writer.Write(frame.png.Length);writer.Write(frame.png);
                    byte[] id=Encoding.UTF8.GetBytes(p.id), title=Encoding.UTF8.GetBytes(p.name), icon=Encoding.UTF8.GetBytes(frame.token);
                    if(id.Length>32||title.Length>80||icon.Length>11)return;
                    Array.Copy(id,0,names,126*i,id.Length);
                    Array.Copy(title,0,names,126*i+33,title.Length);
                    Array.Copy(icon,0,names,126*i+114,icon.Length);
                }
                var pictures=stream.ToArray();
                if(DeckPublishV2(names,names.Length,tiles,tiles.Length,pictures,pictures.Length)!=1)
                    throw new IOException("Catalogue publication");
                }
                rendered=frames;
            }
            icons.Clear();icons.AddRange(next);
            }
            if(QA)Console.Error.WriteLine("Deck: profiles="+sites.Count+" tiles="+icons.Count);
        }
        [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern void DeckSpeed(int mouse,int stick);
        static void SetSpeed(){
            if(!native)return;
            try{DeckSpeed(prefs.mouse,prefs.stick);}catch(EntryPointNotFoundException){}
        }
        public static bool Save(){
            SetSpeed();
            if(Isolated)return true;
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(prefsPath));
                var text=serializer.Serialize(prefs);
                File.WriteAllText(prefsPath+".new",text,new UTF8Encoding(false));
                if(File.Exists(prefsPath))File.Replace(prefsPath+".new",prefsPath,null);
                else File.Move(prefsPath+".new",prefsPath);
                return true;
            }catch(Exception){Console.Error.WriteLine("Deck: preferences not saved");return false;}
        }
        public static DeckSite ById(string id){return icons.Concat(sites).FirstOrDefault(p=>p.id==id);}
        public static DeckSite Match(string url){
            string host=Domain(url);
            return sites.FirstOrDefault(p=>Domain(p.url)==host)??Browser;
        }
        public static DeckSite Selected(){
            lock(gate)return icons.ElementAtOrDefault(native?DeckIndex():0)??Browser;
        }
        public static void Change(DeckSite p,int action,string name=null){
            var order=icons.Skip(1).Select(a=>a.id).ToList();
            order.Remove(p.id);
            prefs.hidden.RemoveAll(a=>a==p.id);
            if(action==-1){
                prefs.artwork.Remove(p.id);
                if(sites.Any(q=>q.id==p.id))prefs.hidden.Add(p.id);
                prefs.pins.RemoveAll(q=>q.id==p.id);
            }else{
                var copy=serializer.Deserialize<DeckSite>(serializer.Serialize(p));
                if(name!=null&&GoodName(name))copy.name=name;
                if(!copy.Valid())return;
                prefs.pins.RemoveAll(q=>q.id==p.id);prefs.pins.Insert(0,copy);
                order.Insert(Math.Min(action,order.Count),p.id);
            }
            prefs.order=order;
            Publish();Save();
        }
    }
    // A conservative request blocklist. Never grant permissions from downloaded profiles.
    static readonly string[] blockedSuffix={"doubleclick.net","googlesyndication.com","googleadservices.com","adservice.google.com","adsrvr.org","adnxs.com","taboola.com","outbrain.com","amazon-adsystem.com","scorecardresearch.com","google-analytics.com","criteo.com","ads.yahoo.com","ads.tiktok.com","analytics.tiktok.com"};
    static bool BlockedHost(string h){return blockedSuffix.Any(d=>h==d||h.EndsWith("."+d,StringComparison.Ordinal));}
    static void BlockRequests(CoreWebView2 v){
        v.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        v.WebResourceRequested+=(s,e)=>{
            if(Catalog.prefs.block&&e.ResourceContext!=CoreWebView2WebResourceContext.Document&&BlockedHost(Domain(e.Request.Uri)))
                e.Response=v.Environment.CreateWebResourceResponse(null,204,"No Content","Cache-Control: no-store");
        };
    }
    static int CatalogTest(){
        Catalog.Init(false);
        var p=new DeckSite{id="demo",name="Test",url="https://example.org/"};
        if(ParseAddress("person@example.org")!=null||ParseAddress("user:secret@example.org")!=null)return 28;
        if(!p.Valid()||ParseAddress("javascript:bad")!=null||ParseAddress("https://127.0.0.1/")!=null||
            ParseAddress("example.org")!=p.url||CleanLink("https://example.org/test?token=redacted#x")!="https://example.org/test"||
            !BlockedHost("one.doubleclick.net")||BlockedHost("notdoubleclick.net")||BlockedHost("doubleclick.net.example"))return 21;
        Console.WriteLine("PASS URL handling, session URL sanitization and blocklist boundary");
        string doc="{\"id\":\"one\",\"schemaVersion\":1,\"url\":\"https://example.org/\",\"name\":\"One\"";
        if(Catalog.Decode(doc+"}")==null||new[]{",\"script\":\"noop\"}",",\"scroll\":0}",",\"mobile\":\"False\"}",",\"zoom\":5}",",\"controls\":\"script\"}"}.Any(x=>Catalog.Decode(doc+x)!=null))return 27;
        Console.WriteLine("PASS typed profile schema: minimal, script, scroll, mobile, zoom, controls");
        if(Catalog.sites.Count!=3||Catalog.icons.Count!=4)return 22;
        Catalog.Change(p,0);if(Catalog.icons[1].id!="demo")return 23;
        Catalog.Change(p,1,"Sample");if(Catalog.icons[2].name!="Sample")return 24;
        Catalog.Change(p,-1);if(Catalog.icons.Any(x=>x.id=="demo"))return 25;
        foreach(var q in Catalog.icons)if(Atlas.Make(q.name,q.icon,q.color).Length!=754176)return 26;
        Console.WriteLine("PASS 3 profiles + browser, add, move, rename, delete, icon atlas");
        return 0;
    }
}
