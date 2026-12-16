// The album is read only after an explicit Tr("Галерея игры","Game gallery") action.
// Supported VODKA storage layout: ASAV v2, JPEG chunk with a bounded preview.
// Never hand a save container to Chromium. Keep originals local and untouched.
using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Phone {
    sealed class Shot : IDisposable {
        public Bitmap Image;
        public DateTime Time;
        public void Dispose(){if(Image!=null) Image.Dispose();Image=null;}
    }
    List<FileInfo> album;
    int photoIndex;
    readonly List<FileInfo> albumSelection=new List<FileInfo>();
    Shot shot;
    readonly List<string> staged=new List<string>();
    const int AlbumMax=128;
    static List<FileInfo> Available(){
        var root=Environment.GetEnvironmentVariable("LARP_DATA_DIR");
        if(string.IsNullOrEmpty(root))root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"larp","data");
        var empty=new List<FileInfo>();
        if(!Path.IsPathRooted(root)||root.StartsWith(@"\\")||root.StartsWith("//"))return empty;
        DirectoryInfo dir=new DirectoryInfo(Path.Combine(root,"7952987A","storage"));
        if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)return empty;
        return dir.EnumerateFiles("GA*",SearchOption.TopDirectoryOnly).Where(f=>
          (f.Attributes&FileAttributes.ReparsePoint)==0&&f.Length>=400&&f.Length<16777216&&
          Regex.IsMatch(f.Name,@"^GA[0-9]+_[0-9]+$",RegexOptions.CultureInvariant))
          .OrderByDescending(f=>f.LastWriteTimeUtc).ThenBy(f=>f.Name).Take(AlbumMax).ToList();
    }
    static bool JpegSize(byte[] jpg){
        // Inspect dimensions before decoding to avoid large allocations on malformed inputs.
        if(jpg.Length<10||jpg[0]!=255||jpg[1]!=216||jpg[jpg.Length-2]!=255||jpg[jpg.Length-1]!=217)return false;
        int i=2;
        while(i+9<jpg.Length&&jpg[i++]==255){
            int marker=jpg[i++],len=(jpg[i]<<8)+jpg[i+1];
            if(len<2||i+len>jpg.Length)return false;
            if(marker==192||marker==193||marker==194){
                if(len<8)return false;
                int h=(jpg[i+3]<<8)+jpg[i+4],w=(jpg[i+5]<<8)+jpg[i+6];
                return w>=32&&w<=4096&&h>=32&&h<=4096;
            }
            if(marker==218)return false;
            i+=len;
        }
        return false;
    }
    static Shot ReadPhoto(FileInfo f){
        try{
            using(var fs=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var br=new BinaryReader(fs)){
                if(fs.Length<400||fs.Length>16777216||br.ReadUInt32()!=0x56415341||br.ReadUInt32()!=2)return null;
                fs.Position=20;long offset=br.ReadUInt32();
                if(offset!=368||offset+28>fs.Length)return null;
                fs.Position=offset+16;
                if(br.ReadUInt32()!=0x4745504a)return null;
                int capacity=br.ReadInt32(), len=br.ReadInt32();
                if(len<64||len>4194304||capacity<len||len>fs.Length-fs.Position)return null;
                var jpg=br.ReadBytes(len);
                if(len!=jpg.Length||!JpegSize(jpg))return null;
                using(var stream=new MemoryStream(jpg,false))
                using(var image=Image.FromStream(stream,true,true)){
                    var copy=new Bitmap(image.Width,image.Height,PixelFormat.Format24bppRgb);
                    using(var g=Graphics.FromImage(copy))g.DrawImageUnscaled(image,0,0);
                    return new Shot{Time=f.LastWriteTime,Image=copy};
                }
            }
        }catch(Exception){return null;}
    }
    void ClearShot(){
        if(shot!=null)shot.Dispose();
        shot=null;album=null;
        albumSelection.Clear();
    }
    void ClearStaged(){
        foreach(var file in staged){try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}}
        staged.Clear();
    }
    void Browse(int delta){
        if(album==null||album.Count==0)return;
        for(int i=0;i<album.Count;i++){
            int next=(photoIndex+delta+album.Count)%album.Count;
            var img=ReadPhoto(album[next]);
            photoIndex=next;
            if(img!=null){
                if(shot!=null)shot.Dispose();
                shot=img;Wake();return;
            }
        }
        Dismiss();Hint(Tr("Нет доступных фото","No photos available"));
    }
    void OpenAlbum(){
        try{
            album=Available();
            if(album.Count>0){
                photoIndex=-1;sheet=Sheet.Album;pointerDown=false;Browse(1);
                return;
            }
        }catch(Exception){}
        Dismiss();Hint(Tr("Нет сохранённых фото","No saved photos"));
    }
    void AlbumPaint(Graphics g) {
        g.Clear(Color.FromArgb(16,19,21));
        if(shot==null||album==null)return;
        var white=Color.FromArgb(241,244,246);
        var green=Color.FromArgb(112,232,174);
        var sub=Color.FromArgb(171,183,191);
        bool ask=sheet==Sheet.Approve;
        Label(g,ask?Tr("Передать фотографию?","Send photo?"):Tr("Галерея игры","Game gallery"),29,white,16,30,480,56,FontStyle.Bold);
        Label(g,ask?(albumTest?Tr("Локальный тест • без сети","Local test • offline"):PublicHost(pendingOrigin)):Tr("Только на этом устройстве","Only on this device"),20,ask?green:sub,16,90,480,57);
        int w=shot.Image.Width,h=shot.Image.Height;
        float scale=Math.Min(480f/w,460f/h);
        int dx=(int)(w*scale),dy=(int)(h*scale);
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.DrawImage(shot.Image,(512-dx)/2,386-dy/2,dx,dy);
        Label(g,shot.Time.ToString("dd.MM.yyyy   HH:mm")+"     "+w+" × "+h,20,sub,12,616,488,54);
        if(ask)Label(g,Tr("Сайт получит фото: ","Photos to send: ")+Math.Max(1,albumSelection.Count),21,white,16,687,480,66);
        else{
            Label(g,Tr("← Назад","← Back"),21,green,16,687,162,66);
            string middle=fileOffer!=null&&fileOffer.multiple?
                (albumSelection.Contains(album[photoIndex])?Tr("Убрать","Remove"):Tr("Добавить","Add"))+" · "+albumSelection.Count:
                (photoIndex+1)+" / "+album.Count;
            Label(g,middle,19,white,162,687,188,66);
            Label(g,Tr("Далее →","Next →"),21,green,334,687,162,66);
        }
        using(var fill=new SolidBrush(Color.FromArgb(29,108,76)))g.FillRectangle(fill,26,785,460,76);
        Label(g,ask?Tr("Передать сайту","Send to site"):albumSelection.Count==0?Tr("Выбрать это фото","Use this photo"):Tr("Выбрать отмеченные: ","Use selected: ")+albumSelection.Count,24,Color.White,26,785,460,76,FontStyle.Bold);
        Label(g,ask?Tr("К фотографиям","Back to photos"):Tr("Отмена","Cancel"),22,sub,26,882,460,74);
    }
    async Task AlbumClick(int x,int y){
        if(shot==null||album==null||x<16||x>496)return;
        if(y>=687&&y<753&&sheet==Sheet.Album){
            if(x<162||x>=350)Browse(x<162?-1:1);
            else if(fileOffer!=null&&fileOffer.multiple){
                var choice=album[photoIndex];
                if(!albumSelection.Remove(choice)&&albumSelection.Count<24)albumSelection.Add(choice);
                Wake();
            }
        }else if(y>=882&&y<956){
            if(sheet==Sheet.Approve){sheet=Sheet.Album;Wake();}else Dismiss();
        }else if(x>=26&&x<486&&y>=785&&y<861){
            if(sheet==Sheet.Album){
                sheet=Sheet.Approve;approvalAfter=ms+420;Wake();return;
            }
            if(ms<approvalAfter||sheet!=Sheet.Approve)return;
            var f=fileOffer;
            if(!StillHere(f)){Dismiss();Hint(Tr("Выберите заново","Choose again"));return;}
            var selected=albumSelection.Count>0?albumSelection.ToArray():new[]{album[photoIndex]};
            if(staged.Count+selected.Length>64){Dismiss();Hint(Tr("Слишком много временных фото","Too many temporary photos"));return;}
            string ext=Accepts(f.accept,"photo.jpg")?".jpg":Accepts(f.accept,"photo.jpeg")?".jpeg":".png";
            var paths=new List<string>();
            dialog=true;
            try{
                foreach(var entry in selected){
                    if(!StillHere(f))return;
                    string path=Path.Combine(Path.GetTempPath(),"iFruitDeck-"+Guid.NewGuid().ToString("N")+ext);
                    using(var image=ReadPhoto(entry)){
                        if(image==null)throw new IOException();
                        using(var fs=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                            staged.Add(path);paths.Add(path);
                            image.Image.Save(fs,ext==".png"?ImageFormat.Png:ImageFormat.Jpeg);
                        }
                    }
                }
                Dismiss();
                await ChooseFiles(f,paths.ToArray());
            }catch(Exception){Dismiss();Hint(Tr("Ошибка выбора фото","Could not select photo"));}
            finally{dialog=false;Wake();}
        }
    }
    int approvalAfter;
}
