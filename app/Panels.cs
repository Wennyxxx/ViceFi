using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Phone {
    enum Field { Address, Name, Page }
    Field field;
    string buffer="";
    bool shifted,gamepad;
    int language, keyFocus,tabOffset,siteOffset;
    DeckSite chosen;
    bool daylight {get{return Catalog.prefs.light;}}
    Color ink {get{return daylight?C("#182338"):C("#F3F6FB");}}
    Color muted {get{return daylight?C("#46556D"):C("#B4C0D2");}}
    Color canvas {get{return daylight?C("#F5F7FB"):C("#141821");}}
    Color paper {get{return daylight?C("#E1E8F4"):C("#252D3B");}}
    Color rule {get{return daylight?C("#C5CDDA"):C("#394359");}}
    Color accent {get{return daylight?C("#194B99"):C("#9DC6FF");}}
    Color alert {get{return daylight?C("#9A3422"):C("#FFAB89");}}
    Color mint {get{return accent;}}
    static Color C(string value){return ColorTranslator.FromHtml(value);}
    static void Round(Graphics g,Color c,int x,int y,int w,int h,int radius=22){
        using(var path=new GraphicsPath())
        using(var brush=new SolidBrush(c)){
            int r=Math.Min(radius*2,Math.Min(w,h));
            path.AddArc(x,y,r,r,180,90);path.AddArc(x+w-r,y,r,r,270,90);
            path.AddArc(x+w-r,y+h-r,r,r,0,90);path.AddArc(x,y+h-r,r,r,90,90);
            path.CloseFigure();g.FillPath(brush,path);
        }
    }
    void Line(Graphics g,string value,int x,int y,int w,int h,float size,Color color,bool bold=false){
        using(var font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(color))
        using(var fmt=new StringFormat{LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
          g.DrawString(value,font,brush,new RectangleF(x,y,w,h),fmt);
    }
    void Badge(Graphics g,DeckSite s,int x,int y,float scale,string choice=null,byte[] preview=null){
        var state=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(scale,scale);
        var art=Catalog.Resolve(s,choice,preview);
        Atlas.Symbol(g,art.symbol,s.name,s.color,art.image,art.Covers(s.artFit));
        g.Restore(state);
    }
    bool IsPanel {get{return sheet>=Sheet.Start;}}
    readonly Stack<Sheet> trail=new Stack<Sheet>();
    static readonly string[] palette={"#185ABC","#387897","#166253","#543F9F","#9D426F","#B33547","#B55215","#725737","#262B3D","#11131C","#687180","#465DA8"};
    string swatch,artMode,artFit;
    byte[] previewIcon;
    void InvalidIcon(){Hint(Tr("Повреждённое изображение","Invalid or damaged image"));}
    async Task PickIcon(){
        if(dialog)return;
        dialog=true;
        try{
            using(var owner=new Form{StartPosition=FormStartPosition.CenterScreen,Size=new Size(2,2),ShowInTaskbar=false,TopMost=true,FormBorderStyle=FormBorderStyle.None})
            using(var dlg=new OpenFileDialog{CheckFileExists=true,RestoreDirectory=true,DereferenceLinks=false,
                Filter=Tr("Изображения|*.png;*.svg;*.webp;*.ico;*.jpg;*.jpeg","Images|*.png;*.svg;*.webp;*.ico;*.jpg;*.jpeg"),Title=Tr("Значок ярлыка • до 2 МБ","Shortcut icon • up to 2 MB")}){
                owner.Show();owner.Activate();
                if(dlg.ShowDialog(owner)!=DialogResult.OK||Expired||paused||sheet!=Sheet.Palette)return;
                var file=new FileInfo(dlg.FileName);
                if(!LocalFile(file))throw new IOException();
                if(file.Length>2097152){Hint(Tr("Значок больше 2 МБ","Icon exceeds 2 MB"));return;}
                if(file.Length==0)throw new InvalidDataException();
                owner.Hide();
                byte[] normalized=await LocalIcon(file);
                if(Expired||paused||IsDisposed||sheet!=Sheet.Palette)return;
                if(normalized==null)throw new InvalidDataException();
                previewIcon=normalized;artMode="local";artFit="auto";
            }
        }catch(NotSupportedException){Hint(Tr("Формат не поддерживается","Unsupported image format"));}
        catch(InvalidDataException){InvalidIcon();}
        catch(UnauthorizedAccessException){Hint(Tr("Нет доступа к файлу","File access denied"));}
        catch(IOException){Hint(Tr("Не удалось прочитать файл","Cannot read file"));}
        catch(TimeoutException){Hint(Tr("Декодер не ответил","Image decoder timed out"));}
        catch(Exception){InvalidIcon();}
        finally{dialog=false;Wake();}
    }
    // The title, frame flag and cancel handler must agree on what Back means.
    bool RootStart {get{return sheet==Sheet.Start && trail.Count==0;}}
    void Panel(Sheet target,bool push=true){
        if(push&&sheet!=target&&IsPanel&&sheet!=Sheet.Keys&&trail.Count<12)trail.Push(sheet);
        if(sheet==Sheet.None)trail.Clear();
        Dismiss();sheet=target;pointerDown=false;Wake();
        if(target==Sheet.Recent)tabOffset=0;
        if(target==Sheet.Library)siteOffset=0;
        if(Catalog.QA)Log("panel "+target);
    }
    void ReturnPage(){
        trail.Clear();Dismiss();if(active==null||Domain(active.url)=="")Panel(Sheet.Start);
    }
    int caret;
    bool selectText;
    void EditAddress(){
        string value=sheet==Sheet.Start?null:active?.url;
        if(sheet!=Sheet.Start&&web?.CoreWebView2!=null&&PublicHost(web.CoreWebView2.Source)!=null)value=web.CoreWebView2.Source;
        Keyboard(Field.Address,PublicHost(value)!=null?value:"");
    }
    void Keyboard(Field what,string value=""){
        bool fromPad=gamepad;gamepad=false;
        Panel(Sheet.Keys);
        language=Catalog.prefs.initialLayout==2?(Russian?1:0):Catalog.prefs.initialLayout;emojiPage=0;editorMenu=false;
        field=what;buffer=value;caret=buffer.Length;selectText=false;keyFocus=0;shifted=false;symbols=false;faces=false;
        if(fromPad)SampleGlass();
        soft=fromPad;if(soft)PadTransition();closingPad=false;padSince=ms;int epoch=++keyboardEpoch;
        if(PageKeys){
            ResizePage(KeyTop);
            _=FollowField(epoch);
        }
        Log("editor="+what+" control="+(soft?"pad":"hardware")+" viewHeight="+web.Height);
    }
    void LineCenter(Graphics g,string value,int x,int y,int w,int h,float size,Color c){
        using(var f=new Font("Segoe UI",size,GraphicsUnit.Pixel))
        using(var b=new SolidBrush(c))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            g.DrawString(value,f,b,new RectangleF(x,y,w,h),fmt);
    }
    void Rule(Graphics g,int y){
        using(var line=new Pen(rule,1.5f))g.DrawLine(line,28,y,484,y);
    }
    void Row(Graphics g,int y,string text,string right="",bool marked=false){
        Rule(g,y);
        if(right=="›"||right=="→")right="";
        Line(g,text,26,y, right==""?451:348,69,23,ink);
        if(right!="")Label(g,right,20,marked?accent:muted,375,y,111,69,marked?FontStyle.Bold:FontStyle.Regular);
    }
    void Coast(Graphics g){
        // A compact skyline drawn in the top margin; never behind text or under the search target.
        var old=g.Save();g.SetClip(new Rectangle(262,81,250,101));
        using(var sun=new SolidBrush(daylight?C("#F18B56"):C("#FF9867")))
        using(var water=new Pen(daylight?C("#315DA0"):C("#87B1E4"),3))
        using(var shade=new SolidBrush(daylight?C("#324E75"):C("#405B81"))){
            g.FillEllipse(sun,350,95,105,105);
            g.FillPolygon(shade,new[]{new Point(274,158),new Point(311,145),new Point(333,147),new Point(362,136),new Point(395,158)});
            g.FillRectangle(shade,459,122,17,36);g.FillRectangle(shade,479,136,18,22);
            g.FillRectangle(shade,483,125,8,16);g.FillRectangle(shade,501,113,14,49);
            using(var bg=new SolidBrush(canvas))g.FillRectangle(bg,262,158,250,30);
            g.DrawLine(water,270,158,512,158);
            g.DrawLine(water,327,167,430,167);g.DrawLine(water,381,176,411,176);
            g.DrawLine(water,456,171,493,171);
        }
        g.Restore(old);
    }
    [System.Runtime.InteropServices.DllImport("iFruitDeck.dll",ExactSpelling=true)]
    static extern int DeckHomeStatus();
    string PanelBrand(){
        if(Private)return Tr("Приватная вкладка","Private tab");
        if(sheet!=Sheet.Start||!Catalog.NativeHome||Catalog.Isolated)return "ViceFi";
        int reason=DeckHomeStatus();
        return reason==0?"ViceFi":"ViceFi · Home H"+reason.ToString("00");
    }
    void PanelPaint(Graphics g){
        g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(canvas);
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Line(g,PanelBrand(),25,15,307,53,22,accent,true);
        Label(g,RootStart?Tr("Закрыть","Close"):Tr("Назад","Back"),22,ink,370,15,130,54);
        if(sheet==Sheet.Start){
            Coast(g);
            Line(g,Tr("Браузер","Browser"),21,91,254,90,48,ink,true);
            Round(g,daylight?C("#193563"):C("#E1EBFF"),24,195,464,82,20);
            Color search=daylight?C("#F4F8F3"):C("#193563");
            using(var pen=new Pen(search,3)){g.DrawEllipse(pen,49,222,22,22);g.DrawLine(pen,68,241,78,251);}
            Line(g,Tr("Поиск или адрес сайта","Search or enter a URL"),92,195,377,82,24,search);
            Line(g,Tr("Быстрый доступ","Quick access"),25,310,452,50,24,ink,true);
            var pins=Catalog.icons.Skip(1).Take(5).ToList();
            for(int i=0;i<pins.Count;i++){
                int x=26+(i%3)*154,y=377+(i/3)*139;
                Badge(g,pins[i],x+75,y+43,1.04f);
                LineCenter(g,pins[i].name,x,y+87,150,40,20,ink);
            }
            if(pins.Count==0){
                Line(g,Tr("Открой сайт и выбери","Open a website and select"),25,394,459,44,23,muted);
                Line(g,Tr("Меню → На главный экран","Menu → Add to Home Screen"),25,442,461,48,24,ink,true);
            }
            Row(g,694,Tr("Вкладки","Tabs"),Catalog.prefs.multi?tabs.Count.ToString():Tr("Выкл","Off"),Catalog.prefs.multi);
            Row(g,771,Tr("Ярлыки телефона","Phone shortcuts"),Math.Max(0,Math.Min(Catalog.icons.Count,Catalog.Capacity)-1)+" / "+Math.Max(0,Catalog.Capacity-1));
            Row(g,848,Tr("Настройки","Settings"));
            Row(g,925,Private?Tr("Завершить приватную сессию","End private session"):Tr("Приватная вкладка","Private tab"),"",true);
        }else if(sheet==Sheet.Tools){
            Line(g,Tr("Меню","Menu"),22,74,458,68,40,ink,true);
            Line(g,address,26,143,460,43,20,muted);
            string[] labels={Tr("Поиск или адрес","Search or address"),Tr("На главный экран","Add to Home Screen"),Tr("Вкладки","Tabs"),Tr("Новая вкладка","New tab"),Tr("Начальная страница","Home page"),Tr("Ярлыки телефона","Phone shortcuts"),Tr("Настройки","Settings"),Tr("Закрыть вкладку","Close tab"),Tr("Версия сайта","Site mode")};
            bool help=FeedHelp();
            for(int i=0;i<labels.Length;i++)Row(g,202+i*74,labels[i],
                i==8&&help?"TikTok":i==0?"X":i==2||i==3?!Catalog.prefs.multi?Tr("Выкл","Off"):i==2?tabs.Count.ToString():"":"",i==0||i==8&&help);
        }else if(sheet==Sheet.Device){
            DevicePanel(g);
        }else if(sheet==Sheet.Options){
            var p=Catalog.prefs;
            Line(g,Tr("Настройки","Settings"),23,77,460,61,36,ink,true);
            Row(g,140,Tr("Язык интерфейса","Interface language"),new[]{Tr("Авто","Auto"),Tr("Русский","Russian"),"English"}[p.uiLanguage],true);
            Row(g,210,Tr("Начальная раскладка","Default keyboard"),p.initialLayout==2?Tr("Авто","Auto"):p.initialLayout==1?Tr("Русская","Russian"):"English",true);
            Row(g,280,Tr("ПКМ — назад","Right-click to go back"),p.rightBack?Tr("Вкл","On"):Tr("Выкл","Off"),p.rightBack);
            Row(g,350,Tr("Многозадачность","Multitasking"),p.multi?Tr("Вкл","On"):Tr("Выкл","Off"),p.multi);
            Row(g,420,Tr("Восстанавливать вкладки","Restore tabs"),p.restore?Tr("Вкл","On"):Tr("Выкл","Off"),p.restore);
            Row(g,490,Tr("Блокировщик рекламы","Ad Blocker"),BlockerLabel(),p.block);
            Row(g,560,Tr("Страниц в памяти","Pages in memory"),new[]{"1","2","3","5"}[p.memory],true);
            Line(g,new[]{Tr("Выгрузка при выходе.","Unload on exit."),Tr("Сон до пяти минут, затем выгрузка.","Sleep for five minutes, then unload."),Tr("До трёх страниц в памяти.","Keep up to three pages in memory."),Tr("До пяти страниц. Больше расход ОЗУ.","Up to five pages. Uses more memory.")}[p.memory],26,617,464,30,17,muted);
            Row(g,651,Tr("Тема","Theme"),p.light?Tr("День","Light"):Tr("Ночь","Dark"),true);
            Rule(g,721);
            Line(g,Tr("Внешние ссылки в приложениях","External links in apps"),26,723,343,37,20,ink);
            Label(g,p.askShortcuts?Tr("Спросить","Ask"):Tr("Сразу","Always"),19,accent,374,723,112,37);
            Line(g,p.askShortcuts?Tr("Спрашивать перед переходом на другой сайт","Ask before opening another site"):Tr("Открывать другой сайт без подтверждения","Open another site without confirmation"),26,760,463,35,18,muted);
            Row(g,798,Tr("Чувствительность","Sensitivity"));
            Rule(g,868);
            Line(g,Tr("Очистить данные сайтов","Clear site data"),26,868,459,57,23,alert);
            Round(g,accent,24,932,464,66,16);
            Label(g,Tr("Готово","Done"),23,canvas,24,932,464,66,FontStyle.Bold);
        }else if(sheet==Sheet.Motion){
            Line(g,Tr("Чувствительность","Sensitivity"),23,84,465,73,36,ink,true);
            var p=Catalog.prefs;
            for(int j=0;j<2;j++){
                int y=225+j*214;
                Line(g,j==0?Tr("Мышь","Mouse"):Tr("Стик","Stick"),24,y,300,67,24,ink,true);
                for(int k=0;k<2;k++){
                    int x=24+k*364;
                    Round(g,paper,x,y+78,100,81);
                    Label(g,k==0?"−":"+",31,accent,x,y+78,100,81);
                }
                Label(g,(j==0?p.mouse:p.stick)+" %",27,ink,133,y+78,246,81);
            }
            Row(g,700,Tr("Сбросить","Reset"));
        }else if(sheet==Sheet.Palette){
            Line(g,Tr("Значок ярлыка","Shortcut icon"),23,84,460,73,39,ink,true);
            var clone=json.Deserialize<DeckSite>(json.Serialize(chosen));clone.color=swatch;clone.artFit=artFit;
            Badge(g,clone,256,247,1.52f,artMode,previewIcon);
            LineCenter(g,chosen.name,20,324,472,56,25,ink);
            for(int j=0;j<palette.Length;j++){
                int x=57+j%4*112,y=381+j/4*89;
                using(var brush=new SolidBrush(C(palette[j])))g.FillEllipse(brush,x,y,68,68);
                if(palette[j]=="#11131C")using(var edge=new Pen(C("#858A94"),1.65f))g.DrawEllipse(edge,x+1,y+1,66,66);
                if(palette[j]==swatch)using(var pen=new Pen(ink,3))g.DrawEllipse(pen,x-5,y-5,78,78);
            }
            var art=Catalog.Resolve(clone,artMode,previewIcon);
            bool full=art.Covers(artFit);
            for(int j=0;j<2;j++){
                bool on=art.image!=null&&(j==0)==full;
                Round(g,on?accent:paper,24+j*234,649,228,63,14);
                Label(g,j==0?Tr("На весь круг","Fill circle"):Tr("Логотип на фоне","Logo on color"),20,on?canvas:art.image==null?muted:ink,24+j*234,649,228,63);
            }
            string[] modes={Tr("Авто","Auto"),Tr("Сайт","Site"),Tr("Буква","Letter"),Tr("Файл…","File…")};
            int selected=artMode=="auto"?0:artMode=="site"?1:artMode=="letter"?2:3;
            for(int j=0;j<4;j++){
                Round(g,selected==j?accent:paper,24+j*117,733,111,63,14);
                Label(g,modes[j],21,selected==j?canvas:ink,24+j*117,733,111,63);
            }
            Round(g,accent,24,817,464,72,16);
            Label(g,Tr("Сохранить","Save"),23,canvas,24,817,464,72,FontStyle.Bold);
        }else if(sheet==Sheet.Erase){
            Line(g,Tr("Данные сайтов","Site data"),21,96,472,89,39,ink,true);
            Line(g,Tr("Выйти из аккаунтов и удалить","Sign out of all sites and clear"),25,246,463,49,24,ink);
            Line(g,Tr("историю, cookies и кэш ViceFi?","history, cookies, and cache?"),25,295,466,49,24,ink);
            Line(g,Tr("Открытые вкладки закроются.","Open tabs will close."),25,378,468,49,22,ink);
            Line(g,Tr("Ярлыки и данные браузера на ПК","This keeps your shortcuts"),25,429,463,45,21,muted);
            Line(g,Tr("останутся на месте.","and desktop browser data."),25,472,467,45,21,muted);
            Rule(g,620);
            Line(g,dialog?Tr("Очистка…","Clearing…"):Tr("Очистить и выйти","Clear and sign out"),26,622,465,83,24,alert,true);
            if(!dialog)Row(g,717,Tr("Отмена","Cancel"));
        }else if(sheet==Sheet.Recent||sheet==Sheet.Library){
            bool lib=sheet==Sheet.Library;
            Line(g,lib?Tr("Ярлыки","Shortcuts"):Tr("Вкладки","Tabs"),24,83,355,74,40,ink,true);
            if(!lib){
                Round(g,plusAt>=0?accent:paper,402,87,84,66,23);
                using(var pen=new Pen(plusAt>=0?canvas:accent,3.6f)){
                    pen.StartCap=pen.EndCap=LineCap.Round;
                    g.DrawLine(pen,431,120,457,120);g.DrawLine(pen,444,107,444,133);
                }
            }
            Line(g,lib?Tr("Свободные места и порядок","Available slots and order"):Private?Tr("Приватная вкладка","Private tab"):Tr("Удерживай + для приватной вкладки","Hold + for a private tab"),26,160,464,42,19,muted);
            var list=Library();
            for(int j=0;j<8;j++){
                int i=j+(lib?siteOffset:tabOffset);
                if(i>=(lib?list.Count:tabs.Count))break;
                int y=218+j*80;
                var p=lib?list[i]:tabs[i].incognito?Catalog.Browser:Catalog.TabIcon(tabs[i].url,tabs[i].key);
                string title=lib?p.name:tabs[i].incognito?Tr("Приватная вкладка","Private tab"):Domain(tabs[i].url);
                if(title=="")title=Tr("Новая вкладка","New tab");
                if(!lib&&i==0)Round(g,paper,24,y,464,71,13);else Rule(g,y);
                Badge(g,p,64,y+35,.65f);
                Line(g,title,104,y,278,70,21,ink,true);
                Label(g,lib?(Pinned(p)?"":"+"):"×",30,mint,400,y,80,70);
            }
            if(lib&&list.Count==0)Line(g,Tr("Закрепи первый сайт через меню.","Pin a site from the menu."),24,222,464,64,23,muted);
            if((lib?list.Count:tabs.Count)>8)Row(g,870,(lib?Tr("Ещё профили","More profiles"):Tr("Ещё вкладки","More tabs")),"→");
        }else if(sheet==Sheet.Manage){
            Line(g,Tr("Ярлык","Shortcut"),24,80,440,64,39,ink,true);
            Badge(g,chosen,256,225,1.6f);LineCenter(g,chosen.name,16,300,480,55,29,ink);
            Label(g,Domain(chosen.url),19,muted,18,358,476,45);
            var labels=new[]{Tr("Открыть","Open"),ManageAction(),Tr("Сдвинуть влево","Move left"),Tr("Сдвинуть вправо","Move right"),Tr("Значок и цвет","Icon and color"),Tr("Убрать с телефона","Remove from phone")};
            int rows=Pinned(chosen)?labels.Length:2;
            for(int i=0;i<rows;i++)Row(g,427+i*78,labels[i],"›",i==1);
        }else DrawKeys(g);
        if(ms<hintUntil){
            if(hint.Length>42){
                Round(g,paper,16,916,480,88,14);
                Label(g,hint,17,ink,28,917,456,85);
            }else{Round(g,paper,25,951,462,55,14);Label(g,hint,18,ink,34,950,444,55);}
        }
    }
    bool Pinned(DeckSite site){
        int i=Catalog.icons.FindIndex(q=>q.id==site.id);
        return i>0 && i<Catalog.Capacity;
    }
    string ManageAction(){return Pinned(chosen)?Tr("Переименовать","Rename"):Tr("Закрепить на телефоне","Pin to phone");}
    List<DeckSite> Library(){
        return Catalog.icons.Skip(1).Concat(Catalog.sites.Where(p=>!Catalog.icons.Any(q=>q.id==p.id))).ToList();
    }
    void PinCurrent(){
        if(Private){Hint(Tr("Недоступно в приватной вкладке","Not available in private mode"));return;}
        string link=CleanLink(web.CoreWebView2.Source);
        if(link==null){Hint(Tr("Сначала открой сайт","Open a website first"));return;}
        string host=Domain(link);
        var known=Catalog.icons.Concat(Catalog.sites).FirstOrDefault(p=>Domain(p.url)==host&&p.id!="browser"&&p.url==link);
        chosen=known??new DeckSite{id=Guid.NewGuid().ToString("N"),url=link,name=host.Split('.').FirstOrDefault(x=>x!="www")??Tr("Сайт","Site"),color="#275B99"};
        Keyboard(Field.Name,chosen.name.Substring(0,Math.Min(20,chosen.name.Length)));
    }
    async Task SiteOpen(DeckSite site){
        if(Private){await Navigate(site.url);return;}
        var t=tabs.FirstOrDefault(q=>q.key==site.id);
        await Switch(t??NewPage(site));
    }
    async Task UIHit(int x,int y){
        if(editorMenu){EditorHit(x,y);return;}
        if(sheet==Sheet.Keys&&field==Field.Page){await KeyHit(x,y);return;}
        if(y<82&&x>=358){CancelPanel();return;}
        if(sheet==Sheet.Keys){await KeyHit(x,y);return;}
        if(sheet==Sheet.Start){
            if(x>=24&&x<488&&y>=195&&y<277)Keyboard(Field.Address);
            else if(y>=367&&y<650){
                if(x<26||x>=488||(x-26)%154>=150||(y-367)%139>133)return;
                int n=1+(y-367)/139*3+(x-26)/154;
                if(n<Catalog.icons.Count)await SiteOpen(Catalog.icons[n]);
            }else if(y>=925&&y<995){
                if(Private)await CloseTab(active);
                else if(Catalog.prefs.multi)await Switch(NewPage(null,true));
                else Hint(Tr("Включи многозадачность","Enable multitasking first"));
            }else if(y>=694&&y<916){
                int n=(y-694)/77;
                if(n==0){if(Catalog.prefs.multi)Panel(Sheet.Recent);else Hint(Tr("Включи многозадачность","Enable multitasking first"));}
                if(n==1)Panel(Sheet.Library);if(n==2)Panel(Sheet.Options);
            }
        }else if(sheet==Sheet.Options){
            var p=Catalog.prefs;
            if(Private){Hint(Tr("Настройки доступны в обычном режиме","Use a regular tab for settings"));return;}
            if(y>=140&&y<210){
                p.uiLanguage=(p.uiLanguage+1)%3;
                Catalog.Save();Catalog.Publish();hintUntil=0;Wake();_=GridNotice();
                foreach(var page in tabs)if(page.view!=null)_=ApplyTikTokStyle(page.view);
            }else if(y>=210&&y<280){p.initialLayout=(p.initialLayout+2)%3;Catalog.Save();Wake();}
            else if(y>=280&&y<350){p.rightBack=!p.rightBack;Catalog.Save();Wake();}
            else if(y>=350&&y<651){
                if(y<420)p.multi=!p.multi;
                else if(y<490)p.restore=!p.restore;
                else if(y<560){await ToggleBlocker();return;}
                else p.memory=(p.memory+1)%4;
                ChangePrefs();
            }else if(y>=651&&y<721){
                p.light=!p.light;
                web.CoreWebView2.Profile.PreferredColorScheme=p.light?Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light:Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark;
                Catalog.Save();Invalidate();Wake();
            }else if(y>=721&&y<798){p.askShortcuts=!p.askShortcuts;Catalog.Save();Wake();}
            else if(y>=798&&y<868)Panel(Sheet.Motion);
            else if(y>=868&&y<925)Panel(Sheet.Erase);
            else if(y>=932&&y<998)CancelPanel();
        }else if(sheet==Sheet.Motion){
            var p=Catalog.prefs;
            if(y>=700&&y<769)p.mouse=p.stick=100;
            else{
                int d=x>=24&&x<124?-20:x>=388&&x<488?20:0;
                if(y>=303&&y<384)p.mouse=Math.Max(20,Math.Min(300,p.mouse+d));
                else if(y>=517&&y<598)p.stick=Math.Max(20,Math.Min(300,p.stick+d));
                else return;
            }
            Catalog.Save();Wake();
        }else if(sheet==Sheet.Palette){
            if(y>=649&&y<712&&x>=24&&x<488){
                if(Catalog.Resolve(chosen,artMode,previewIcon).image!=null){artFit=x<258?"cover":"logo";Wake();}
                return;
            }
            if(y>=733&&y<796&&x>=24&&x<488){
                int option=(x-24)/117;
                if(option==3)await PickIcon();
                else{artMode=new[]{"auto","site","letter"}[option];artFit="auto";previewIcon=null;Wake();}
                return;
            }
            if(y>=817&&y<889&&x>=24&&x<488){
                var clone=json.Deserialize<DeckSite>(json.Serialize(chosen));clone.color=swatch;clone.artFit=artFit;
                int index=Catalog.icons.FindIndex(a=>a.id==chosen.id);
                if(index>0){
                    string mode=previewIcon==null?artMode:Catalog.StoreLocal(previewIcon);
                    if(mode==null){Hint(Tr("Не удалось сохранить значок","Could not save icon"));return;}
                    if(mode=="auto")Catalog.prefs.artwork.Remove(chosen.id);
                    else Catalog.prefs.artwork[chosen.id]=mode;
                    if(chosen.id=="telegram")Catalog.prefs.telegramPaletteChosen=true;
                    Catalog.Change(clone,index-1);chosen=clone;previewIcon=null;_=GridNotice();
                }
                CancelPanel();return;
            }
            for(int j=0;j<palette.Length;j++)
                if(Math.Abs(x-91-j%4*112)<48&&Math.Abs(y-415-j/4*89)<43){swatch=palette[j];Wake();break;}
        }else if(sheet==Sheet.Erase){
            if(y>=622&&y<705)await ClearSiteData();
            else if(y>=717&&y<790)CancelPanel();
        }else if(sheet==Sheet.Device){
            if(x>=22&&x<490&&y>=215&&y<655&&(y-215)%110<102)await ChooseDevice((y-215)/110);
            else if(x>=22&&x<490&&y>=866&&y<935&&!Private&&IsTikTokHost(Domain(deviceUrl))&&
                    deviceUrl==web.CoreWebView2.Source){
                var p=Catalog.prefs;p.closeTikTokOffer=!p.closeTikTokOffer;
                if(!Catalog.Save()){p.closeTikTokOffer=!p.closeTikTokOffer;Hint(Tr("Не удалось сохранить выбор","Could not save your choice"));}
                else foreach(var page in tabs)if(page.view!=null)_=ApplyTikTokStyle(page.view);
                Wake();
            }
        }else if(sheet==Sheet.Tools&&y>=202&&y<868){
            int n=(y-202)/74;
            if((n==2||n==3)&&!Catalog.prefs.multi){Hint(Tr("Включи многозадачность","Enable multitasking first"));return;}
            switch(n){
                case 0:EditAddress();break;
                case 1:PinCurrent();break;
                case 2:Panel(Sheet.Recent);break;
                case 3:await AddTab(Private);break;
                case 4:Panel(Sheet.Start);break;
                case 5:Panel(Sheet.Library);break;
                case 6:Panel(Sheet.Options);break;
                case 7:await CloseTab(active);break;
                case 8:
                    deviceUrl=web.CoreWebView2.Source;
                    if(!Trusted(deviceUrl)||!success||!settled)Hint(Tr("Сначала открой сайт","Open a website first"));
                    else Panel(Sheet.Device);
                    break;
            }
        }else if(sheet==Sheet.Library||sheet==Sheet.Recent){
            bool lib=sheet==Sheet.Library;
            var list=Library();
            if(y>=870&&y<=950){
                if(lib)siteOffset=siteOffset+8<list.Count?siteOffset+8:0;
                else tabOffset=tabOffset+8<tabs.Count?tabOffset+8:0;
            }else if(y>=218&&y<858){
                int i=(y-218)/80+(lib?siteOffset:tabOffset);
                if(lib){if(i<list.Count){chosen=list[i];Panel(Sheet.Manage);}}
                else if(i<tabs.Count){if(x>=400)await CloseTab(tabs[i]);else await Switch(tabs[i]);}
            }
        }else if(sheet==Sheet.Manage&&y>=427&&y<896){
            int n=(y-427)/78;
            int k=Catalog.icons.FindIndex(q=>q.id==chosen.id)-1;
            if(n==0){await SiteOpen(chosen);return;}
            if(n==1){Keyboard(Field.Name,chosen.name);return;}
            if(k<0||!Pinned(chosen))return;
            if(n==2||n==3)Catalog.Change(chosen,Math.Max(0,k+(n==2?-1:1)));
            if(n==4){swatch=chosen.color;artFit=chosen.artFit;previewIcon=null;artMode=Catalog.Preference(chosen);Panel(Sheet.Palette);return;}
            if(n==5)Catalog.Change(chosen,-1);
            CancelPanel();
            Hint(Tr("Ярлыки обновлены","Shortcuts updated"));if(n!=5)_=GridNotice();
        }
    }
    void CancelPanel(){
        if(dialog)return;
        if(sheet==Sheet.None)return;
        if(editorMenu){editorMenu=false;contextItems.Clear();Wake();return;}
        if(sheet==Sheet.Keys&&soft&&field!=Field.Page){FoldEditor();return;}
        if(sheet==Sheet.Link){CancelOffer();return;}
        if(sheet==Sheet.Approve){sheet=Sheet.Album;Wake();return;}
        if(PageKeys){Dismiss();return;}
        if(IsPanel&&trail.Count!=0){Panel(trail.Pop(),false);return;}
        if(RootStart){Finish();return;}
        if(IsPanel){ReturnPage();return;}
        Dismiss();
    }
    const int KeysHeight=344, KeyTop=H-KeysHeight;
    bool soft,symbols,closingPad;
    int padSince,foldSince,keyboardEpoch;
    int padGuardUntil;
    void PadTransition(){padGuardUntil=unchecked(ms+180);}
    bool PageKeys {get{return sheet==Sheet.Keys&&soft&&field==Field.Page;}}
    bool Sliding {get{return (sheet==Sheet.Keys&&soft&&ms-padSince<220)||(closingPad&&ms-foldSince<165);}}
    bool IsKeyTest {get{return mode=="--keys-fixture"&&session==0;}}
    sealed class Keycap {
        public readonly string id;
        public readonly Rectangle box;
        public readonly int row;
        public Keycap(string k,int a,int b,int w,int h,int r){id=k;box=new Rectangle(a,b,w,h);row=r;}
    }
    List<Keycap> Caps(){
        var v=new List<Keycap>(48);
        var lines=faces?(emojiPage==0?new[]{"😀😂🥰😎😉😅😍😭🙃😴","👍👋👏🙏🔥🎉🚀💯🤝💪","😇🤔😳🥺👩‍💻👎❤️💔"}:
            new[]{"🤣😆😁😊😘😋😜🤪🤩🥳","😏😒😔😢😤😡🤬🤯😱😈","💀🤡👀😐🤦🤷👌✌️"}):
            symbols?new[]{"1234567890","-/:;()$&@\"","!?.,_+*#%="}:
            language==0?new[]{"qwertyuiop","asdfghjkl","zxcvbnm"}:
                        new[]{"йцукенгшщзх","фывапролджэ","ячсмитьбюё"};
        if(symbols&&shifted)lines=new[]{"[]{}#%^*+=","_\\|~<>€£¥•","!?.,;:'&@"};
        for(int r=0;r<3;r++){
            int y=13+r*70;
            var letters=shifted?lines[r].ToUpperInvariant():lines[r];
            int margin=r==1&&language==0&&!symbols&&!faces?29:r==2?56:4;
            if(r==2)v.Add(new Keycap(faces?"emojiPage":"⇧",5,y,47,60,r));
            int width=W-margin*2;
            var split=Boundaries(letters);
            for(int j=0;j+1<split.Length;j++){
                int a=margin+width*j/(split.Length-1);
                int b=margin+width*(j+1)/(split.Length-1);
                v.Add(new Keycap(letters.Substring(split[j],split[j+1]-split[j]),a+3,y,b-a-6,60,r));
            }
            if(r==2)v.Add(new Keycap("⌫",460,y,47,60,r));
        }
        v.Add(new Keycap(symbols||faces?"lettersKey":"123",6,223,58,60,3));
        v.Add(new Keycap("face",70,223,52,60,3));
        bool addr=field==Field.Address;
        v.Add(new Keycap("spaceKey",128,223,addr?195:251,60,3));
        if(addr)v.Add(new Keycap(".",329,223,50,60,3));
        v.Add(new Keycap("doneKey",385,223,121,60,3));
        v.Add(new Keycap("globe",15,289,69,51,4));
        v.Add(new Keycap("hide",428,289,69,51,4));
        return v;
    }
    void MoveKey(string cmd){
        var caps=Caps();
        var c=caps[Math.Min(keyFocus,caps.Count-1)];
        int dir=cmd=="keyL"||cmd=="caretLeft"?-1:1;
        if(cmd=="keyU"||cmd=="keyD"){
            int row=c.row+(cmd=="keyD"?1:-1),mid=c.box.X+c.box.Width/2;
            var t=caps.Where(k=>k.row==row).OrderBy(k=>Math.Abs(k.box.X+k.box.Width/2-mid)).FirstOrDefault();
            if(t!=null)keyFocus=caps.IndexOf(t);
        }else{
            int i=keyFocus+dir;
            if(i>=0&&i<caps.Count&&caps[i].row==c.row)keyFocus=i;
        }
    }
    void RestoreViewport(){
        if(sheet!=Sheet.Keys)return;
        ++keyboardEpoch;editorMenu=false;
        if(soft){PadTransition();foldSince=ms;closingPad=true;}
        if(PageKeys&&web!=null&&!web.IsDisposed)ResizePage(H-Bar);
        soft=false;buffer="";gamepad=false;
    }
    async Task FollowField(int epoch){
        var v=web;
        foreach(int delay in new[]{46,186}){
            await Task.Delay(delay);
            if(epoch!=keyboardEpoch||!PageKeys||IsDisposed||paused||v!=web||v.IsDisposed)return;
            try{
                var visible=await Bounded(v.CoreWebView2.ExecuteScriptAsync(@"(()=>{
                  let a=document.activeElement;
                  while(a?.shadowRoot?.activeElement)a=a.shadowRoot.activeElement;
                  if(!a||a===document.body)return false;
                  let b=a.getBoundingClientRect();
                  const edge=Math.min(innerHeight,visualViewport?.height||innerHeight);
                  if(b.bottom>edge-16||b.top<14){
                    a.scrollIntoView({block:b.height<edge-32?'center':'nearest',inline:'nearest',behavior:'instant'});
                  }
                  return true;
                })()"),800);
                if(epoch!=keyboardEpoch||!PageKeys||v!=web)return;
                if(visible=="false"){Dismiss();SetEdit(false);return;}
                Wake();
            }catch(TimeoutException){return;}
            catch(System.Runtime.InteropServices.COMException){return;}
            catch(InvalidOperationException){return;}
        }
    }
    void DrawKeys(Graphics g){
        if(!PageKeys){
            Line(g,field==Field.Name?Tr("Имя ярлыка","Shortcut name"):Tr("Поиск или адрес","Search or address"),23,98,472,68,37,ink,true);
            Round(g,paper,23,200,466,88,16);
            if(buffer.Length==0)Line(g,field==Field.Address?Tr("Адрес или поисковый запрос","Search or enter an address"):Tr("Название","Name"),37,200,438,88,22,muted);
            DrawEditorText(g);
            if(!soft){
                Round(g,accent,24,316,464,71,16);
                Label(g,field==Field.Name?Tr("Сохранить","Save"):Tr("Перейти","Go"),23,canvas,24,316,464,71,FontStyle.Bold);

            }
        }
        if(soft)DrawPad(g,false);
        if(editorMenu)PaintContext(g);
    }
    bool faces,editorMenu;
    int emojiPage;
    void FoldEditor(){
        if(!soft)return;
        PadTransition();soft=false;gamepad=false;closingPad=false;Wake();
    }
    void EditorPopup(int x,int y,bool pad){
        if(editorMenu){editorMenu=false;contextItems.Clear();Wake();return;}
        if(!pad&&(x<23||x>=489||y<200||y>=288))return;
        FoldEditor();
        contextItems.Clear();
        contextItems.Add(Tuple.Create("copy",Tr("Копировать","Copy")));
        contextItems.Add(Tuple.Create("paste",Tr("Вставить","Paste")));
        contextItems.Add(Tuple.Create("cut",Tr("Вырезать","Cut")));
        contextItems.Add(Tuple.Create("selectAll",Tr("Выделить всё","Select all")));
        contextItems.Add(Tuple.Create("dismiss",Tr("Отмена","Cancel")));
        contextLeft=Math.Max(12,Math.Min(116,x-120));contextTop=302;
        editorMenu=true;Wake();
    }
    void EditorHit(int x,int y){
        int dy=y-contextTop-8;
        string action=x>=contextLeft+8&&x<contextLeft+376&&dy>=0&&dy/68<contextItems.Count&&dy%68<64?
            contextItems[dy/68].Item1:"dismiss";
        editorMenu=false;contextItems.Clear();gamepad=false;
        EditorAction(action);
    }
    void EditorAction(string action){
        if(action=="selectAll")EditBuffer("selectAll");
        else if(action=="copy"||action=="cut"){
            if(buffer.Length!=0){
                Clipboard.SetText(buffer,TextDataFormat.UnicodeText);
                if(action=="cut"){selectText=true;EditBuffer("erase");}
                Hint(action=="copy"?Tr("Скопировано","Copied"):Tr("Вырезано","Cut"));
            }
        }else if(action=="paste"&&Clipboard.ContainsText()){
            string text=Clipboard.GetText(TextDataFormat.UnicodeText);
            if(text.Length>8192){Hint(Tr("Слишком длинный текст","Text is too long"));return;}
            text=text.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            if(text.Length>0)EditBuffer("insert",text);
        }
        Wake();
    }
    // One run per grapheme, shared with erase/caret movement. Keep the
    // visible boundaries for pointer hit testing, not UTF-16 column counts.
    readonly List<Tuple<float,int>> editorStops=new List<Tuple<float,int>>();
    void DrawEditorText(Graphics g){
        editorStops.Clear();
        var points=Boundaries(buffer);
        int pos=Array.BinarySearch(points,caret);
        if(pos<0){pos=~pos;caret=points[pos];}
        var saved=g.Save();
        g.SetClip(new Rectangle(36,207,440,74));
        using(var font=new Font("Segoe UI",22,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(ink))
        using(var fmt=(StringFormat)StringFormat.GenericTypographic.Clone()){
            fmt.FormatFlags|=StringFormatFlags.MeasureTrailingSpaces|StringFormatFlags.NoWrap;
            fmt.LineAlignment=StringAlignment.Center;
            var runs=new Dictionary<int,Tuple<string,Bitmap,float>>();
            Func<int,Tuple<string,Bitmap,float>> measure=i=>{
                Tuple<string,Bitmap,float> run;
                if(runs.TryGetValue(i,out run))return run;
                string piece=buffer.Substring(points[i],points[i+1]-points[i]);
                Bitmap pic=(piece.Length>0&&piece[0]>=0x2000)?KeyPicture(piece):null;
                float width=pic!=null?29:Math.Max(1f,g.MeasureString(piece,font,4096,fmt).Width);
                return runs[i]=Tuple.Create(piece,pic,width);
            };
            int start=pos;float used=0;
            while(start>0&&used+measure(start-1).Item3<=429){used+=measure(--start).Item3;}
            float x=38;
            for(int i=start;i<points.Length&&x<476;i++){
                editorStops.Add(Tuple.Create(x,points[i]));
                if(!selectText&&i==pos)using(var pen=new Pen(accent,2))g.DrawLine(pen,x,227,x,261);
                if(i==points.Length-1)break;
                var run=measure(i);
                if(selectText)using(var highlight=new SolidBrush(daylight?C("#B1CEF8"):C("#355684")))
                    g.FillRectangle(highlight,x,222,run.Item3+1,44);
                if(run.Item2!=null)g.DrawImage(run.Item2,x+1,231,26,26);
                else g.DrawString(run.Item1,font,brush,new RectangleF(x,213,run.Item3+4,62),fmt);
                x+=run.Item3;
            }
        }
        g.Restore(saved);
    }
    readonly Color[] glassSamples=new Color[12*8];
    int pressedKey=-1,pressEnd;
    void SampleGlass(){
        // Average a sparse set of pixels into a coarse, in-memory colour field.
        // No screenshot, glyph mask, prediction database or clipboard access.
        for(int j=0;j<8;j++)for(int i=0;i<12;i++){
            int r=0,b=0,g=0,n=0;
            if(field==Field.Page)for(int y=H-Bar-KeysHeight+j*43;y<H-Bar-KeysHeight+j*43+43;y+=5)
            for(int x=i*42;x<i*42+42;x+=5){
                int z=(y*W+x)*4;b+=pixels[z];g+=pixels[z+1];r+=pixels[z+2];n++;
            }
            Color c;
            if(n!=0)c=Color.FromArgb(r/n,g/n,b/n);
            else{
                c=paper;
            }
            glassSamples[j*12+i]=c;
        }
    }
    static GraphicsPath SoftRect(RectangleF r,float radius){
        var path=new GraphicsPath();
        float d=Math.Min(Math.Min(r.Width,r.Height),radius*2);
        path.AddArc(r.X,r.Y,d,d,180,90);path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    void GlassSurface(Graphics g){
        using(var path=SoftRect(new RectangleF(0,0,W,KeysHeight+34),29)){
            var save=g.Save();g.SetClip(path,CombineMode.Intersect);
            using(var texture=new Bitmap(12,8)){
                for(int j=0;j<8;j++)for(int i=0;i<12;i++)texture.SetPixel(i,j,glassSamples[j*12+i]);
                using(var brush=new SolidBrush(daylight?C("#E4E6EB"):C("#191A1E")))g.FillRectangle(brush,0,0,W,KeysHeight);
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(texture,new Rectangle(-60,-62,W+120,KeysHeight+124));
            }
            using(var haze=new LinearGradientBrush(new Point(0,-1),new Point(0,KeysHeight+2),
                daylight?Color.FromArgb(186,239,242,246):Color.FromArgb(207,18,19,23),
                daylight?Color.FromArgb(210,228,232,238):Color.FromArgb(222,20,20,23)))g.FillRectangle(haze,0,0,W,KeysHeight);

            g.Restore(save);
        }
    }
    void GlassKey(Graphics g,Rectangle r,bool selected,bool special,bool action,bool pressed){
        RectangleF rect=new RectangleF(r.X+.75f,r.Y+.75f,r.Width-1.5f,r.Height-1.5f);
        if(pressed)rect.Inflate(-1.5f,-2);
        var white=Color.White;
        int intensity=daylight?(special?105:200):(special?35:63);
        Color top=Color.FromArgb(intensity+18,white),bottom=Color.FromArgb(intensity,white);
        if(daylight&&special){top=Color.FromArgb(108,160,169,186);bottom=Color.FromArgb(120,139,149,164);}
        if(action){top=C("#1386FF");bottom=C("#006EF4");}
        if(selected){top=daylight?C("#D4EDFF"):C("#D3E7FD");bottom=daylight?C("#B2D7FF"):C("#B2CEEF");}
        var under=rect;under.Y+=1.4f;
        using(var path=SoftRect(rect,15.5f))
        using(var shade=SoftRect(under,15.5f))
        using(var shadow=new SolidBrush(Color.FromArgb(daylight?28:43,0,0,0)))
        using(var face=new LinearGradientBrush(new Point(0,r.Top-1),new Point(0,r.Bottom+1),top,bottom))
        using(var gloss=new LinearGradientBrush(new Point(0,r.Top-1),new Point(0,r.Bottom+1),Color.FromArgb(daylight?235:106,white),Color.FromArgb(daylight?65:14,white)))
        using(var pen=new Pen(gloss,1.3f)){
            g.FillPath(shadow,shade);g.FillPath(face,path);g.DrawPath(pen,path);
            if(selected)using(var focus=new Pen(daylight?C("#0051AA"):C("#64AEFF"),3))g.DrawPath(focus,path);
        }
    }
    void KeyMark(Graphics g,string icon,Rectangle box,Color fg){
        var state=g.Save();
        g.TranslateTransform(box.Left+box.Width/2f,box.Top+box.Height/2f);
        using(var pen=new Pen(fg,2.4f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
        using(var fill=new SolidBrush(fg)){
            if(icon=="⇧"){
                var outline=new[]{new Point(-14,1),new Point(0,-13),new Point(14,1),new Point(7,1),new Point(7,12),new Point(-7,12),new Point(-7,1)};
                if(shifted)g.FillPolygon(fill,outline);else g.DrawPolygon(pen,outline);
            }else if(icon=="⌫"){
                g.DrawPolygon(pen,new[]{new Point(-15,0),new Point(-5,-10),new Point(13,-10),new Point(13,10),new Point(-5,10)});
                g.DrawLine(pen,0,-4,8,4);g.DrawLine(pen,8,-4,0,4);
            }else if(icon=="face"){
                g.DrawEllipse(pen,-13,-13,26,26);g.FillEllipse(fill,-6,-5,3.8f,4.2f);g.FillEllipse(fill,3,-5,3.8f,4.2f);g.DrawArc(pen,-7,-5,14,12,24,132);
            }else if(icon=="globe"){
                g.DrawEllipse(pen,-15,-15,30,30);g.DrawEllipse(pen,-6,-15,12,30);
                g.DrawLine(pen,-14,-5,14,-5);g.DrawLine(pen,-14,5,14,5);
            }else if(icon=="hide"){
                g.DrawRectangle(pen,-15,-12,30,17);
                for(int i=-10;i<=10;i+=5)g.FillEllipse(fill,i-1,-9,2.7f,2.7f);
                g.DrawLine(pen,-6,-1,6,-1);g.DrawLines(pen,new[]{new Point(-6,10),new Point(0,15),new Point(6,10)});
            }else if(icon=="doneKey"){
                pen.Width=3.5f;
                if(field==Field.Address){g.DrawLine(pen,-13,0,13,0);g.DrawLines(pen,new[]{new Point(3,-10),new Point(13,0),new Point(3,10)});}
                else g.DrawLines(pen,new[]{new Point(-12,0),new Point(-3,9),new Point(13,-9)});
            }
        }
        g.Restore(state);
    }
    // Shared by the two keyboard pages and the local editor.
    readonly Dictionary<string,Bitmap> keyPictures=new Dictionary<string,Bitmap>();
    Bitmap KeyPicture(string value){
        Bitmap img;
        if(keyPictures.TryGetValue(value,out img))return img;
        var ids=new List<string>();
        for(int i=0;i<value.Length;i++){
            if(char.IsSurrogate(value,i)&&!char.IsSurrogatePair(value,i))return null;
            int cp=char.ConvertToUtf32(value,i);
            if(cp>65535)i++;
            if(cp!=0xfe0f)ids.Add(cp.ToString("x",CultureInfo.InvariantCulture));
        }
        string name="Deck.Keys."+string.Join("-",ids)+".png";
        using(var data=typeof(Phone).Assembly.GetManifestResourceStream(name)){
            if(data!=null)using(var raw=Image.FromStream(data))img=new Bitmap(raw);
        }
        if(img!=null)keyPictures[value]=img;
        return img;
    }
    void DrawPad(Graphics g,bool outgoing){
        double t=Math.Max(0,Math.Min(1,(ms-(outgoing?foldSince:padSince))/(outgoing?165d:220d)));
        double shift=outgoing?t*t:Math.Pow(1-t,3);
        int y=KeyTop+(int)Math.Round(KeysHeight*shift);
        if(IsKeyTest&&shift>0&&shift<1)Log("keypad "+(outgoing?"out":"in")+" y="+y);
        var save=g.Save();g.TranslateTransform(0,y);
        GlassSurface(g);
        Color glyph=daylight?C("#111216"):C("#FAFAFC");
        var caps=Caps();
        for(int i=0;i<caps.Count;i++){
            var k=caps[i];var r=k.box;
            bool sel=i==keyFocus,done=k.id=="doneKey",accessory=k.row<0||k.row==4;
            bool special=k.id=="emojiPage"||k.id=="⌫"||k.id=="⇧"||k.id=="123"||k.id=="lettersKey"||k.id=="face";
            if(!accessory||sel)GlassKey(g,r,sel,special,done,i==pressedKey&&ms<pressEnd);

            Color fg=sel?C("#071F3D"):done?Color.White:glyph;
            if(k.id=="emojiPage")Label(g,emojiPage==0?"1/2":"2/2",16,fg,r.Left,r.Top,r.Width,r.Height);
            else if(k.id=="⇧"||k.id=="⌫"||done||k.id=="globe"||k.id=="hide"||k.id=="face")KeyMark(g,k.id,r,fg);
            else{
                if(faces&&k.row<3&&!special){
                    var image=KeyPicture(k.id);
                    int size=Math.Min(34,r.Width-3);
                    if(image!=null)g.DrawImage(image,r.X+(r.Width-size)/2,r.Y+(r.Height-size)/2,size,size);
                    else Label(g,k.id,22,fg,r.Left,r.Top,r.Width,r.Height);
                    continue;
                }
                bool word=k.id.Length>1;
                string val=k.id=="spaceKey"?Tr("Пробел","space"):k.id=="lettersKey"?Tr("АБВ","ABC"):k.id;
                Label(g,val,word?20:k.row<0?24:29,fg,r.Left,r.Top-1,r.Width,r.Height);
            }
        }
        g.Restore(save);
    }
    async Task KeyHit(int x,int y){
        if(!soft){
            if(x>=23&&x<489&&y>=200&&y<288){
                if(gamepad){PadTransition();SampleGlass();soft=true;gamepad=false;closingPad=false;padSince=ms;}
                else if(editorStops.Count>0){caret=editorStops.OrderBy(p=>Math.Abs(x-p.Item1)).First().Item2;selectText=false;}
                Wake();return;
            }
            if(x>=24&&x<488&&y>=316&&y<387)await VirtualKey("doneKey");
            return;
        }
        if(y<KeyTop||ms-padSince<175)return;
        var caps=Caps();
        int i=caps.FindIndex(k=>k.box.Contains(x,y-KeyTop));
        if(i<0)return;
        keyFocus=i;await VirtualKey(caps[i].id);
    }
    async Task VirtualKey(string k){
        pressedKey=keyFocus;pressEnd=ms+125;
        if(k=="emojiPage"){emojiPage=1-emojiPage;Wake();return;}
        if(k=="hide"){CancelPanel();return;}
        if(k=="globe"){language=1-language;symbols=faces=shifted=false;keyFocus=Caps().FindIndex(a=>a.id=="globe");return;}
        if(k=="face"){faces=!faces;symbols=shifted=false;keyFocus=Caps().FindIndex(a=>a.id=="face");return;}
        if(k=="123"||k=="lettersKey"){symbols=k=="123";faces=false;shifted=false;keyFocus=Caps().FindIndex(a=>a.row==3);return;}
        if(k=="⇧"){shifted=!shifted;return;}
        if(k=="doneKey"){
            if(field==Field.Page){Dismiss();await Blur();return;}
            if(field==Field.Address){
                var url=ParseAddress(buffer);
                if(url==null){Hint(Tr("Проверь адрес HTTPS","Check the HTTPS address"));return;}
                // Use the current controller so Chromium keeps the previous
                // document and any form state; never manufacture a GET replay.
                if(parent==null&&!active.key.StartsWith("tab-")&&Domain(active.url)!=Domain(url))
                    active.key="tab-"+Guid.NewGuid().ToString("N");
                active.y=0;await Navigate(url);
            }else{
                var name=buffer.Trim();
                if(!GoodName(name)){Hint(Tr("Имя: от 1 до 20 символов","Name: 1–20 characters"));return;}
                int k0=Catalog.icons.FindIndex(p=>p.id==chosen.id);
                if(!Pinned(chosen)&&Catalog.icons.Count>=Catalog.Capacity){Hint(Tr("Нет свободных мест","No free slots"));return;}
                bool rename=Pinned(chosen);
                Catalog.Change(chosen,k0>0?k0-1:Catalog.icons.Count-1,name);
                trail.Clear();Panel(Sheet.Library,false);
                Hint(rename?Tr("Ярлык переименован","Shortcut renamed"):Tr("Ярлык добавлен","Shortcut added"));_=GridNotice();
            }
            return;
        }
        if(k=="spaceKey")k=" ";
        if(!symbols&&shifted&&k.Length==1)shifted=false;
        if(field==Field.Page){if(k=="⌫")await EraseElement();else await Insert(k);return;}
        EditBuffer(k=="⌫"?"erase":"insert",k);
    }
    static int[] Boundaries(string text){
        var points=new List<int>();int previous=-1,regional=0;
        for(int i=0;i<text.Length;){
            int ch=char.IsSurrogatePair(text,i)?char.ConvertToUtf32(text,i):text[i];
            var category=CharUnicodeInfo.GetUnicodeCategory(text,i);
            bool ri=ch>=0x1F1E6&&ch<=0x1F1FF;
            if(i==0||!(previous==0x200D||ch==0x200D||ch==0xFE0F||ch==0xFE0E||(ch>=0xE0020&&ch<=0xE007F)||ch>=0x1f3fb&&ch<=0x1f3ff||ri&&regional%2==1||
               category==UnicodeCategory.NonSpacingMark||category==UnicodeCategory.SpacingCombiningMark||category==UnicodeCategory.EnclosingMark))points.Add(i);
            regional=ri?regional+1:0;previous=ch;i+=ch>65535?2:1;
        }
        points.Add(text.Length);return points.ToArray();
    }
    void EditBuffer(string op,string value=""){
        if(op=="selectAll"){selectText=buffer.Length>0;caret=buffer.Length;return;}
        var pts=Boundaries(buffer);
        int prev=pts.LastOrDefault(x=>x<caret),next=pts.FirstOrDefault(x=>x>caret);
        if(op=="caretLeft")caret=selectText?0:prev;
        else if(op=="caretRight")caret=selectText||next==0?buffer.Length:next;
        else{
            int from=selectText?0:op=="erase"?prev:caret;
            int to=selectText?buffer.Length:op=="delete"&&next>0?next:caret;
            string ins=op=="insert"?value:"";
            if(buffer.Length+ins.Length-(to-from)>(field==Field.Name?20:8192)){Hint(Tr("Слишком длинный текст","Text is too long"));return;}
            buffer=buffer.Remove(from,to-from).Insert(from,ins);caret=from+ins.Length;
            if(caret<buffer.Length)caret=Boundaries(buffer).First(n=>n>=caret);
        }
        selectText=false;
    }
    int plusAt=-1;
    static bool NearPlus(int x,int y){return x>=395&&x<493&&y>=83&&y<158;}
    async Task AddTab(bool secret){
        if(!Catalog.prefs.multi){Hint(Tr("Включи многозадачность","Enable multitasking first"));return;}
        if(tabs.Count>=12){Hint(Tr("Закрой одну из 12 вкладок","Close one of the 12 tabs first"));return;}
        await Switch(NewPage(null,secret));
    }
    [System.Runtime.InteropServices.DllImport("iFruitDeck.dll",ExactSpelling=true)]
    static extern int DeckGridPending();
    int gridNotice;
    async Task GridNotice(){
        int ticket=++gridNotice;
        if(!Catalog.NativeHome)return;
        await Task.Delay(420);
        if(ticket!=gridNotice||Expired||paused||IsDisposed||!IsPanel||DeckGridPending()==0)return;
        Hint(Tr("Изменения вступят в силу при следующем открытии телефона","Changes take effect the next time you open the phone"));
        hintUntil=ms+3400;
    }
    async Task<bool> DeckCommand(string line){
        if(line=="uiBack"){
            try{
                if(dialog)return true;
                if(sheet!=Sheet.None)CancelPanel();
                else if(editing)await Blur();
                else if(unchecked(ms-padGuardUntil)>=0)Finish();
            }finally{if(session!=0&&!Expired)LzBackHandled(session);}
            return true;
        }
        if(line.StartsWith("rightClick ")||line.StartsWith("padContext ")){
            if(dialog)return true;
            if(sheet==Sheet.Context){Dismiss();return true;}
            if(sheet==Sheet.Keys&&field!=Field.Page){
                var xy=line.Split(' ');int xx,yy;
                if(xy.Length==3&&int.TryParse(xy[1],out xx)&&int.TryParse(xy[2],out yy))
                    EditorPopup(xx,yy,line.StartsWith("padContext "));
                return true;
            }
            if(line.StartsWith("rightClick ")&&Catalog.prefs.rightBack){
                if(sheet!=Sheet.None)CancelPanel();
                else if(editing){sheet=Sheet.Edit;Wake();}
                else Previous();
            }else{
                var coords=line.Split(' ');int cx,cy;
                if(coords.Length==3&&int.TryParse(coords[1],out cx)&&int.TryParse(coords[2],out cy))
                    await ContextPress(cx,cy);
            }
            return true;
        }
        if(editorMenu){
            if(line=="uiBack"||line=="cancelPanel")CancelPanel();
            else if(line.StartsWith("down ")){
                var xy=line.Split(' ');int xx,yy;
                if(xy.Length==3&&int.TryParse(xy[1],out xx)&&int.TryParse(xy[2],out yy))EditorHit(xx,yy);
            }
            return true;
        }
        if(line=="padSpace"||line=="padLanguage"){
            if(!dialog&&soft&&sheet==Sheet.Keys){
                if(line=="padSpace")await VirtualKey("spaceKey");
                else{
                    int focus=keyFocus;
                    await VirtualKey("globe");
                    keyFocus=Math.Min(focus,Caps().Count-1);
                }
            }
            return true;
        }
        if(line=="cancelPanel"){CancelPanel();return true;}
        if((!DeckMode&&!IsKeyTest)||dialog)return false;
        if(line=="pad"){gamepad=true;return true;}
        if(line=="tabNext"||line=="tabPrev"){
            int delta=line=="tabNext"?1:-1;
            if(sheet==Sheet.Album)Browse(delta);
            else if(!editing&&!pointerDown&&parent==null&&
                    (sheet==Sheet.None||sheet==Sheet.Start||sheet==Sheet.Recent))
                await CycleTab(delta);
            return true;
        }
        if(line=="tools"&&sheet==Sheet.None){Panel(Sheet.Tools);return true;}
        if((line=="address"||line=="padAddress")&&(sheet==Sheet.None||IsPanel)){
            gamepad=line=="padAddress";
            if(gamepad&&sheet==Sheet.Keys){PadTransition();SampleGlass();soft=true;gamepad=false;padSince=ms;Wake();return true;}
            if(gamepad&&editing&&sheet==Sheet.None)Keyboard(Field.Page);
            else EditAddress();
            return true;
        }
        if(line=="newTab"&&Catalog.prefs.multi&&(sheet==Sheet.None||IsPanel)){await AddTab(Private);return true;}
        if(sheet==Sheet.Keys){
            if(field!=Field.Page&&(line=="cut"||line=="copy"||line=="paste")){EditorAction(line);return true;}
            if(field!=Field.Page&&(line=="selectAll"||line=="delete"||line.StartsWith("caret"))){EditBuffer(line);return true;}
            if(PageKeys&&line.StartsWith("wheel "))return true;
            if(PageKeys&&(line.StartsWith("char ")||line=="paste"||line=="cut"||line=="copy"||line=="selectAll"||line=="erase"||line=="enter"||line=="tab"||line.StartsWith("caret")||line=="delete"||line.StartsWith("down ")||line.StartsWith("wheel "))){
                bool consume=line.StartsWith("down ")||line.StartsWith("wheel ");
                Dismiss();return consume;
            }
            if(soft&&line.StartsWith("down ")){PadTransition();soft=false;Wake();return true;}
            if(line=="accept"&&soft){var keys=Caps();await VirtualKey(keys[Math.Min(keyFocus,keys.Count-1)].id);}
            else if(line=="erase"||line=="padErase")await VirtualKey("⌫");
            else if(line=="enter"||line=="padDone")await VirtualKey("doneKey");
            else if(line.StartsWith("char ")){
                if(soft){PadTransition();soft=false;Wake();}
                int c;if(int.TryParse(line.Substring(5),out c)&&c>=32&&c<=65535)await VirtualKey(((char)c).ToString());
            }
            else if(soft&&(line.StartsWith("key")||line.StartsWith("caret")))MoveKey(line);

        }
        if(!IsPanel)return false;
        if(line.StartsWith("up "))gamepad=false;
        var a=line.Split(' ');int x,y;
        if(a.Length==3&&int.TryParse(a[1],out x)&&int.TryParse(a[2],out y)){
            if(a[0]=="down"){
                plusAt=-1;
                if(sheet==Sheet.Recent&&NearPlus(x,y)){plusAt=ms;return true;}
                await UIHit(x,y);
            }else if(plusAt>=0){
                if(sheet!=Sheet.Recent||!NearPlus(x,y))plusAt=-1;
                else if(a[0]=="up"){
                    int elapsed=ms-plusAt;plusAt=-1;
                    if(elapsed>=0&&elapsed<=5000)await AddTab(Private||elapsed>=550);
                }
            }
        }
        return true;
    }
}
