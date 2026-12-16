using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using System.Threading.Tasks;
using System.Text;
namespace Deck {
    public static class Entry {
        // Only a completed park can hand a control to another native session.
        // No lock spans a UI callback, a WebView operation or the lifetime of a tab.
        static Phone parked;
        static int configured;
        static Lease latest;
        internal sealed class Lease {
            internal readonly TaskCompletionSource<int> done=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal volatile bool expired;
            internal volatile Phone owner;
            internal int beat=Environment.TickCount;
            internal void Finish(Phone p,int code){
                if(p!=null){
                    if(!expired && latest==this && Interlocked.CompareExchange(ref parked,p,null)==null){
                        if(expired || latest!=this){
                            if(Interlocked.CompareExchange(ref parked,null,p)==p)p.Close();
                        }
                    }else p.Close();
                }
                done.TrySetResult(code);
            }
            internal void Retire(){
                expired=true;
                var p=owner;
                if(p==null)return;
                Interlocked.CompareExchange(ref parked,null,p);
                try{p.BeginInvoke(new Action(()=>{if(p.lease==this&&!p.IsDisposed)p.Close();}));}
                catch(InvalidOperationException){}
            }
        }
        public static int Test(string[] args){return Phone.TestMain(args);}
        public static int Run(string value){
            ulong id;
            if(!ulong.TryParse(value,out id))return 21;
            // RunDeck(0) is the bridge's catalogue bootstrap, not a WebView session.
            // Publish saved tiles before the GameUI provider starts listening.
            if(id==0){
                try{Phone.Catalog.Init(true);return 0;}
                catch(Exception e){Console.Error.WriteLine("Deck catalogue: "+e.GetType().Name);return 24;}
            }
            if(!Phone.IsAlive(id))return 0;
            var code=Serve(id,false);
            if(code!=0&&Phone.IsAlive(id))return Serve(id,true);
            return code;
        }
        static int Serve(ulong id,bool home){
            var prior=Volatile.Read(ref latest);
            if(prior!=null&&!prior.done.Task.Wait(750))prior.Retire();
            if(!Phone.IsAlive(id))return 0;
            var ticket=new Lease();
            if(Interlocked.CompareExchange(ref latest,ticket,prior)!=prior)return 23;
            try{
                var old=Interlocked.Exchange(ref parked,null);
                bool attached=false;
                if(!home&&old!=null&&!old.IsDisposed){
                    ticket.owner=old;
                    try{
                        old.BeginInvoke(new Action(()=>{
                            if(ticket.expired||!Phone.IsAlive(id)){ticket.Finish(old,0);return;}
                            old.lease=ticket;
                            old.Reattach(id,ticket.Finish);
                        }));
                        attached=true;
                    }catch(InvalidOperationException){}
                }
                if(!attached){
                    var sta=new Thread(()=>{
                        Phone instance=null;
                        try{
                            if(ticket.expired||!Phone.IsAlive(id))return;
                            Phone.Catalog.Init(true);
                            if(Interlocked.CompareExchange(ref configured,1,0)==0){
                                try{CoreWebView2Environment.SetLoaderDllFolderPath(Path.GetDirectoryName(typeof(Entry).Assembly.Location));}
                                catch{Interlocked.Exchange(ref configured,0);throw;}
                            }
                            using(instance=new Phone("--phone",id)){
                                instance.lease=ticket;instance.rescueHome=home;
                                ticket.owner=instance;
                                instance.Detached=ticket.Finish;
                                if(!ticket.expired)Application.Run(instance);
                            }
                        }catch(Exception e){Console.Error.WriteLine("Deck STA: "+e.GetType().Name);}
                        finally{if(instance==null)ticket.Finish(null,22);else instance.EndRun();}
                    });
                    sta.IsBackground=true;sta.Name="iFruitDeck UI";
                    sta.SetApartmentState(ApartmentState.STA);
                    sta.Start();
                }
                // Independent of the STA timer: a blocked COM call cannot own the
                // launch slot forever. Healthy sessions have no lifetime cap.
                int staleAt=0;
                while(!ticket.done.Task.Wait(90)){
                    int now=Environment.TickCount;
                    if(ticket.expired||latest!=ticket)return 0;
                    if(!Phone.IsAlive(id)){
                        if(staleAt==0)staleAt=now;
                        if(unchecked(now-staleAt)>2450){ticket.Retire();return 0;}
                    }else if(!Phone.VisibleSession(id)){
                        Volatile.Write(ref ticket.beat,now);
                    }else if(unchecked(now-Volatile.Read(ref ticket.beat))>17000){
                        ticket.Retire();return 24;
                    }
                }
                return ticket.done.Task.Result;
            }catch(Exception){ticket.Retire();return 22;}
            finally{ticket.done.TrySetResult(0);}
        }
    }
}

internal sealed partial class Phone {
    ulong session;
    internal Deck.Entry.Lease lease;
    bool Expired {get{return lease!=null&&lease.expired;}}
    void Pulse(){if(lease!=null)Volatile.Write(ref lease.beat,Environment.TickCount);}
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int LzVisible(ulong id);
    internal static bool VisibleSession(ulong id){return LzVisible(id)!=0;}
    bool Publish(byte flags){
        if(Expired||paused||session==0||LzFrame(session,flags,pixels,pixels.Length)==0)return false;
        lastDelivered=ms;
        return true;
    }
    bool paused,exitRequested;
    internal Action<Phone,int> Detached;
    internal void EndRun(){var cb=Detached;Detached=null;if(cb!=null)cb(null,Failure);}
    void Finish(){
        if(session==0)Close();else exitRequested=true;
    }
    internal async void Reattach(ulong id,Action<Phone,int> cb){
        Detached=cb;
        try{
            session=id;exitRequested=false;
            Pulse();ResetWatch();
            await Bounded(StartDeck(),8500);
            if(Expired||IsDisposed||!IsAlive(id)){Close();return;}
            paused=false;Wake();clock.Start();_=Consume();
        }catch(Exception e){Console.Error.WriteLine("Deck resume "+e.GetType().Name);Failure=8;Close();}
    }
    async Task Park(){
        if(paused)return;
        if(!Private)RememberSession();
        CancelHistory();ReleasePointer();
        paused=true;clock.Stop();
        for(int i=0;busy&&i<24&&!IsDisposed;i++)await Task.Delay(12);
        if(busy||Expired||recovering){Close();return;}
        if(IsDisposed)return;
        Dismiss();SetEdit(false);DropCapture();pointerDown=false;
        if(parent!=null)ReturnToParent();
        await Bounded(SleepTab(),2350);
        if(Expired||IsDisposed){Close();return;}
        if(Private){tabs.Remove(active);active=null;}
        SaveTabs();allowedHosts.Clear();session=0;
        if(Catalog.QA)Console.Error.WriteLine("Deck: parked "+tabs.Count);
        if(Catalog.prefs.memory==0){Close();return;}
        var cb=Detached;Detached=null;if(cb!=null)cb(this,0);
    }
    internal int Failure;
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int LzRead(ulong id,[Out]byte[] msg,int max);
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int LzFrame(ulong id,byte flags,byte[] pixels,int bytes);
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern void LzBackHandled(ulong id);
    [DllImport("iFruitDeck.dll",ExactSpelling=true)] static extern int LzActive(ulong id);
    internal static bool IsAlive(ulong id){return LzActive(id)!=0;}
    async Task Consume(){
        var buf=new byte[128];var id=session;
        try{
            while(!IsDisposed&&!Expired&&session==id){
                if(!IsAlive(id)||exitRequested){await Park();return;}
                if(recovering||!ready){await Task.Delay(15);continue;}
                int n=LzRead(id,buf,buf.Length);
                if(n<0){await Park();return;}
                if(n==0){await Task.Delay(10);continue;}
                if(Expired||!IsAlive(id))continue;
                var text=Encoding.ASCII.GetString(buf,0,n);
                var owner=web;
                try{await Bounded(ProcessCommand(text),8000);}
                catch(TimeoutException){
                    if(!IsDisposed&&!Expired&&session==id&&!dialog){
                    // A slow click, focus check or swipe is not a renderer crash.
                    if(owner==web){ReleasePointer();NoteDelay();}
                    }
                }catch(Exception){if(!IsDisposed)Hint("Повторите действие");}
            }
            if(Expired&&!IsDisposed)Close();
        }catch(Exception){if(!IsDisposed)Close();}
    }
}
