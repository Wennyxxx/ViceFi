// Small iFruitDeck RGBA atlas built from original vector geometry and system typography.
// Layout: 2 * 104x104 tile, 256x76 caption, 2 * 384x192 status labels, all RGBA8.
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
internal static class Atlas {
 static Color Hex(string v){return ColorTranslator.FromHtml("#"+v);}
 static void Text(Graphics g,string t,int w,int cy,int sz,Color c,bool bold){
  using(var f=new Font("Segoe UI",sz,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
  using(var b=new SolidBrush(c))
  using(var a=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
    g.DrawString(t,f,b,w/2,cy,a);
 }
 // All marks are drawn locally. Profiles supply a palette and a built-in symbol.
 // An opaque square can cover the disc. Transparent marks retain their padding.
 internal static bool Cover(Image picture,string fit){
    if(picture==null||fit=="logo")return false;
    if(fit=="cover")return true;
    var b=picture as Bitmap;
    if(b==null||b.Width!=b.Height)return false;
    for(int y=2;y<b.Height;y+=12)for(int x=2;x<b.Width;x+=12)
        if(b.GetPixel(x,y).A<245)return false;
    return true;
 }
 // Offline vector artwork for web shortcuts. Opaque discs use the full
 // texture; the logo variant leaves the user's chosen backplate visible.
 internal static Bitmap PlayBadge(){
    var image=new Bitmap(256,256,PixelFormat.Format32bppArgb);
    using(var g=Graphics.FromImage(image)){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.Clear(Hex("D40D28"));
        g.FillPolygon(Brushes.White,new[]{new Point(92,70),new Point(190,128),new Point(92,186)});
    }
    return image;
 }
 internal static string Signature(Image photo){
    var b=(Bitmap)photo;
    string s="F";
    foreach(var p in new[]{new Point(-70,-50),new Point(70,-50),new Point(-70,50),new Point(70,50),new Point(0,0)}){
        Color c=b.GetPixel(128+p.X,128+p.Y);
        s+=((c.R*3+c.G*6+c.B)/160).ToString("x");
    }
    return s;
 }
 public static void Symbol(Graphics g,string icon,string label,string color,Image picture=null,bool cover=false){
    var state=g.Save();
    Color tint=ColorTranslator.FromHtml(color);
    g.SmoothingMode=SmoothingMode.AntiAlias;
    using(var bg=new SolidBrush(tint))g.FillEllipse(bg,-39.5f,-39.5f,79,79);
    using(var pen=new Pen(Color.White,3f)){
        pen.StartCap=pen.EndCap=LineCap.Round;
        if(picture!=null){
    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
    if(cover){
        using(var fill=new TextureBrush(picture,WrapMode.TileFlipXY)){
            fill.TranslateTransform(-39.5f,-39.5f);
            fill.ScaleTransform(79f/picture.Width,79f/picture.Height);
            g.FillEllipse(fill,-39.5f,-39.5f,79,79);
        }
    }else{
        using(var edges=new ImageAttributes()){
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(picture,new Rectangle(-26,-26,52,52),0,0,picture.Width,picture.Height,GraphicsUnit.Pixel,edges);
        }
    }
   }else if(icon=="globe"){
            g.DrawEllipse(pen,-22,-22,44,44);g.DrawEllipse(pen,-10,-22,20,44);g.DrawLine(pen,-21,0,21,0);
            g.DrawLine(pen,-17,-13,17,-13);g.DrawLine(pen,-17,13,17,13);
        }else if(icon=="play"){
            g.FillPolygon(Brushes.White,new Point[]{new Point(-11,-18),new Point(19,0),new Point(-11,18)});
        }else if(icon=="paper"){
            g.FillPolygon(Brushes.White,new Point[]{new Point(-25,1),new Point(23,-18),new Point(12,21),new Point(-2,9),new Point(13,-6),new Point(-7,6)});
        }else if(icon=="note"){
            pen.Width=6;g.DrawLine(pen,3,-19,3,10);g.DrawArc(pen,4,-35,31,31,90,90);g.FillEllipse(Brushes.White,-15,1,18,18);
   }else {
    var match=Regex.Match(label,@"[\p{L}\p{Nd}]");
    Text(g,match.Success?StringInfo.GetNextTextElement(label,match.Index).ToUpperInvariant():"?",0,0,34,Color.White,true);
   }
    }
    g.Restore(state);
 }
 static void Tile(Graphics g,bool active,string name,string icon,string color,Image picture,bool cover){
    var state=g.Save();g.TranslateTransform(52,52);g.ScaleTransform(1f,1.12f);
    Symbol(g,icon,name,color,picture,cover);
    if(active)using(var p=new Pen(Color.White,2.75f))g.DrawEllipse(p,-43,-43,86,86);
    g.Restore(state);
 }
 static void Main(string[] a){
    File.WriteAllBytes(a[0],Make("Browser","globe","#155FC2"));
    if(a.Length==2){
        Native(a[1],"globe","#155FC2"); Native(a[1],"play","#D40D28");
        Native(a[1],"paper","#30A4DE"); Native(a[1],"note","#0D0E19"); Native(a[1],"letter","#305083");
    }
 }
 static void Native(string dir,string icon,string color){
  File.WriteAllBytes(Path.Combine(dir,icon+".png"),NativePng(icon,"?",color,null));
 }
 internal static byte[] NativePng(string icon,string label,string color,Image picture,bool cover=false,bool rgba=false){
  using(var stream=new MemoryStream())
  using(var hi=new Bitmap(512,512,PixelFormat.Format32bppPArgb))
  using(var b=new Bitmap(256,256,PixelFormat.Format32bppArgb)){
    using(var g=Graphics.FromImage(hi)){
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(255.5f,255.5f);g.ScaleTransform(6.36f,6.36f);
        Symbol(g,icon,label,color,picture,cover);
    }
    // Downsample premultiplied colours. Bleed the nearest interior RGB
    // under fully transparent texels to keep linear sampling free of black.
    using(var g=Graphics.FromImage(b)){
        g.CompositingMode=CompositingMode.SourceCopy;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.DrawImage(hi,new Rectangle(0,0,256,256),0,0,512,512,GraphicsUnit.Pixel);
    }
    for(int y=0;y<256;y++)for(int x=0;x<256;x++){
        double dx=x-127.5,dy=y-127.5,r2=dx*dx+dy*dy;
        if(r2<123*123)continue;
        double scale=122/Math.Sqrt(r2);
        var edge=b.GetPixel((int)(128+dx*scale),(int)(128+dy*scale));
        int a=(int)Math.Round(255*Math.Max(0,Math.Min(1,126.1-Math.Sqrt(r2))));
        b.SetPixel(x,y,Color.FromArgb(a,edge));
    }
    if(rgba){
        var pixels=new byte[256*256*4];
        var bits=b.LockBits(new Rectangle(0,0,256,256),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{
            for(int y=0;y<256;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),pixels,1024*y,1024);
        }finally{b.UnlockBits(bits);}
        for(int i=0;i<pixels.Length;i+=4){byte blue=pixels[i];pixels[i]=pixels[i+2];pixels[i+2]=blue;}
        return pixels;
    }
    b.Save(stream,ImageFormat.Png);return stream.ToArray();
  }
 }
 internal static byte[] Make(string name,string icon,string color,Image picture=null,bool cover=false,bool russian=false){
  using(var f=new MemoryStream()){
  for(int t=0;t<5;t++){
   int w=t<2?104:t==2?256:384,h=t<2?104:t==2?76:192;
   using(var b=new Bitmap(w,h,PixelFormat.Format32bppArgb)){
    using(var g=Graphics.FromImage(b)){
     g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
     if(t<2)Tile(g,t==1,name,icon,color,picture,cover);
     if(t==2){
      // Only glyph alpha: the game supplies the live caption below it.
      // Keep cap height independent of descenders and label length.
      using(var face=new FontFamily("Microsoft Sans Serif"))
      using(var p=new GraphicsPath())
      using(var ink=new SolidBrush(Color.FromArgb(230,230,230))){
       string label=name;
       for(;;){
        p.Reset();
        p.AddString(label,face,0,26,new PointF(0,0),StringFormat.GenericTypographic);
        if(p.GetBounds().Width<=144f||label.Length<3)break;
        label=label.Substring(0,label.Length-2)+"…";
       }
       var bounds=p.GetBounds();
       g.PixelOffsetMode=PixelOffsetMode.HighQuality;
       g.TranslateTransform(128f-bounds.X-bounds.Width/2,36f-bounds.Y-bounds.Height/2);
       g.FillPath(ink,p);
      }
     }
     if(t>=3){
      g.TranslateTransform(140,0);Tile(g,false,name,icon,color,picture,cover);g.ResetTransform();
      Text(g,t==3?name:russian?"Кадр не получен":"No frame received",w,130,30,Color.White,true);
      Text(g,t==3?(russian?"Открытие…":"Opening…"):(russian?"Назад, чтобы выйти":"Back to exit"),w,169,20,Hex("88DDB3"),false);
     }
    }
    var q=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    var raw=new byte[w*h*4];Marshal.Copy(q.Scan0,raw,0,raw.Length);b.UnlockBits(q);
    for(int i=0;i<raw.Length;i+=4){var a0=raw[i];raw[i]=raw[i+2];raw[i+2]=a0;}
    f.Write(raw,0,raw.Length);
   }
  }
  return f.ToArray();
  }
 }
}
