using Microsoft.Maui.ApplicationModel;
using Plugin.MauiMtAdmob.Controls;
using Predict.Services;

static class Model
{
    public static bool Queued, OffUI, ThrowAdd, ThrowRemove;
    public static Queue<Action> UI = new();
    public static List<string> Events = new();
    public static Action<MTAdView>? OnConnect;
    public static void AssertUI(){if(OffUI)throw new Exception("UI property accessed from delay continuation");}
    public static void Drain(){while(UI.TryDequeue(out var a))a();}
}
sealed class Clock : IBannerRecoveryScheduler
{
    public sealed class Ticket(double due, Action callback) : IDisposable
    {
        public double Due=due; public Action Callback=callback;public bool Cancelled,Fired;
        public void Dispose()=>Cancelled=true;
    }
    public double Now; public List<Ticket> Tickets=[];
    public IDisposable Schedule(TimeSpan delay,Action callback){Model.AssertUI();var t=new Ticket(Now+delay.TotalSeconds,callback);Tickets.Add(t);return t;}
    public void Advance(double seconds){Now+=seconds;foreach(var t in Tickets.Where(t=>!t.Fired&&!t.Cancelled&&t.Due<=Now).ToArray()){t.Fired=true;Enqueue(t);}}
    public void Enqueue(Ticket t){Model.OffUI=true;try{MainThread.BeginInvokeOnMainThread(t.Callback);}finally{Model.OffUI=false;}}
}
static class RecoveryTests
{
    static void Check(bool ok,string m){if(!ok)throw new Exception("FAIL recovery: "+m);}
    sealed class Fixture
    {
        public Backend Backend=new();public AdsConsentCoordinator Gate;public Clock Clock=new();public ConsentedBanner Host;
        public Fixture(double margin=12){Gate=new(Backend);Host=new(){HeightRequest=60,Margin=new(0,0,0,margin),Handler=new Handler(new Provider(Gate,Clock))};Host.RaiseLoaded();Gate.Start();Backend.Allowed=true;Backend.Update!(false);Backend.Init!();}
        public MTAdView Ad=>(MTAdView)Host.Children[0];
        public void Fail(){Ad.Fail();Model.Drain();}
        public void Tick(){Clock.Advance(60);Model.Drain();}
    }
    public static void Run()
    {
        Model.Queued=true;
        foreach(var margin in new[]{0d,12d})foreach(var initial in new[]{true,false})
        {
            var f=new Fixture(margin);var old=f.Ad;var oldHandler=(Handler)old.Handler!;var native=(Android.Gms.Ads.AdView)oldHandler.PlatformView!;
            Check(old.HeightRequest==0,"Connect starts child at zero");
            if(!initial){old.LoadedAd();Model.Drain();old.Refresh();}
            var requests=MTAdView.ConnectRequests;
            f.Fail();Check(!old.RequestInFlight,"failure releases modeled plugin admission");Check(f.Host.HeightRequest==0&&f.Host.Margin==new Thickness(0),"failure collapse");
            Check(f.Clock.Tickets.Count==1,"failure must schedule exactly one bounded recovery");
            f.Clock.Advance(59);Model.Drain();Check(MTAdView.ConnectRequests==requests,"no request before 60s");
            f.Fail();f.Host.RaiseLoaded();Check(f.Clock.Tickets.Count==1,"duplicate failures/Loaded do not move deadline");
            Model.Events.Clear();f.Clock.Advance(1);Check(MTAdView.ConnectRequests==requests,"timer only dispatches UI");
            var refreshes=MTAdView.RefreshRequests;old.Refresh();Check(MTAdView.RefreshRequests==refreshes+1&&MTAdView.ConnectRequests==requests,"SDK activity before retirement counted independently");
            var retiredAtConnect=false;
            Model.OnConnect=_=>retiredAtConnect=native.Destroyed&&oldHandler.Destroyed&&old.Subscribers==0&&!native.Attached;
            Model.Drain();Model.OnConnect=null;
            Check(retiredAtConnect,"old native/plugin retirement before new Connect");
            Check(MTAdView.ConnectRequests==requests+1&&f.Ad!=old,"one new Connect without injected success");
            Check(f.Host.HeightRequest==60&&f.Host.Margin==new Thickness(0,0,0,margin)&&f.Ad.HeightRequest==0,"pending geometry before success");
            Check(native.Destroyed&&oldHandler.Destroyed&&old.Subscribers==0,"old owner retired/unsubscribed");
            Check(Model.Events.IndexOf("remove")<Model.Events.IndexOf("native-destroy")&&Model.Events.IndexOf("plugin-destroy")<Model.Events.IndexOf("connect"),"retire before Connect");
            f.Host.RaiseLoaded();f.Gate.Resume();Check(MTAdView.ConnectRequests==requests+1,"pending banner reused on duplicate Loaded/readiness");
            old.LoadedAd();old.Fail();Model.Drain();Check(f.Host.HeightRequest==60,"late old callbacks ignored");
            f.Fail();f.Tick();Check(MTAdView.ConnectRequests==requests+1&&f.Clock.Tickets.Count==1,"failed replacement has no repeated retry");
            f.Ad.LoadedAd();Model.Drain();f.Fail();f.Tick();Check(MTAdView.ConnectRequests==requests+1,"success never refunds budget");
            f.Host.RaiseUnloaded();
        }
        WithdrawalRemovalFailure();
        RetirementEligibility();
        ReentrantEpochs();
        Visibility();
        Exceptions();
        QueueOrderings();
        SchedulerBoundary();
        Console.WriteLine("Recovery core: 4 initial/later failure and margin scenarios passed");
    }
    static void WithdrawalRemovalFailure()
    {
        var f=new Fixture();var old=f.Ad;var handler=(Handler)old.Handler!;
        var native=(Android.Gms.Ads.AdView)handler.PlatformView!;native.AdListener=new object();
        var requests=MTAdView.ConnectRequests;Model.Events.Clear();
        Model.ThrowRemove=true;f.Gate.ShowPrivacyOptions();Model.Drain();
        // Assert AFTER the coordinator's swallowed optional callback boundary.
        Check(!f.Gate.IsReady&&f.Host.Children.Count==1&&f.Ad==old,"withdrawal retains failed-removal ownership");
        Check(native.Paused&&native.AdListener is null&&handler.Destroyed,"BR-01 failed removal still quiesces native/plugin independently");
        Check(!native.Destroyed&&!handler.Disconnected&&old.Handler==handler&&handler.PlatformView==native,"failed removal preserves ToPlatform resources");
        Check(!BannerAdLifecycle.GetObserve(old)&&old.Subscribers==0,"withdrawal detaches outcome observer");
        Model.ThrowRemove=true;f.Host.RaiseUnloaded();
        Check(native.Steps.Count(s=>s=="pause")==1&&Model.Events.Count(e=>e=="plugin-destroy")==1,"partial retirement idempotent across repeated failed removal");
        Check(!native.Destroyed&&!handler.Disconnected&&MTAdView.ConnectRequests==requests,"no destroy/disconnect/Connect while removal fails");
        f.Host.RaiseUnloaded();
        Check(f.Host.Children.Count==0&&native.Destroyed&&handler.Disconnected,"later successful removal completes retirement");
        Check(Model.Events.Count(e=>e=="native-destroy")==1&&Model.Events.Count(e=>e=="plugin-destroy")==1,"successful cleanup does not repeat completed stages");
        var count=native.Steps.Count;f.Host.RaiseUnloaded();
        Check(native.Steps.Count==count&&MTAdView.ConnectRequests==requests,"completed retirement idempotent");
        // Pause failure must not prevent listener clearing/plugin unsubscription.
        var broken=new Fixture();var brokenAd=broken.Ad;var brokenHandler=(Handler)brokenAd.Handler!;
        var brokenNative=(Android.Gms.Ads.AdView)brokenHandler.PlatformView!;brokenNative.ThrowOnPause=true;brokenNative.AdListener=new object();
        Model.ThrowRemove=true;broken.Gate.ShowPrivacyOptions();Model.Drain();
        Check(brokenNative.AdListener is null&&brokenHandler.Destroyed&&!brokenHandler.Disconnected,"independent quiescence after Pause exception");
        brokenNative.ThrowOnPause=false;broken.Host.RaiseUnloaded();
        Check(brokenNative.Paused&&brokenNative.Destroyed&&brokenHandler.Disconnected,"unfinished Pause retried on later cleanup");
        // Removal can throw after managed/native detachment and framework disconnect.
        var partial=new Fixture();var partialAd=partial.Ad;var partialHandler=(Handler)partialAd.Handler!;
        var partialNative=(Android.Gms.Ads.AdView)partialHandler.PlatformView!;
        partial.Host.Children.AfterRemove=child=>{child.Handler?.DisconnectHandler();throw new Exception("post-removal callback failed");};
        partial.Gate.ShowPrivacyOptions();Model.Drain();
        Check(partial.Host.Children.Count==0&&partialNative.Paused&&partialHandler.Destroyed&&!partialNative.Destroyed,"partial removal quiesces captured resources despite framework disconnect");
        partial.Host.Children.AfterRemove=null;partial.Host.RaiseUnloaded();
        Check(partialNative.Destroyed&&partialNative.Steps.Count(s=>s=="pause")==1,"later cleanup finishes captured partial retirement once");
        Console.WriteLine("BR-01: privacy removal failure, repeated partial retirement, later safe cleanup, independent Pause failure and post-detach exception passed");
    }
    static void RetirementEligibility()
    {
        foreach(var mode in new[]{"host","ancestor","handler","context","hide-show","detach-reattach"})
        {
            var f=new Fixture();var parent=new Grid();f.Host.Parent=parent;var handler=f.Host.Handler!;
            var old=f.Ad;var oldHandler=(Handler)old.Handler!;var native=(Android.Gms.Ads.AdView)oldHandler.PlatformView!;
            f.Fail();var requests=MTAdView.ConnectRequests;
            f.Host.Children.AfterRemove=_=>
            {
                switch(mode)
                {
                    case "host":f.Host.IsVisible=false;break;
                    case "ancestor":parent.IsVisible=false;break;
                    case "handler":f.Host.Handler=null;break;
                    case "context":handler.MauiContext=null;break;
                    case "hide-show":f.Host.IsVisible=false;f.Host.IsVisible=true;break;
                    case "detach-reattach":f.Host.Handler=null;f.Host.Handler=handler;break;
                }
            };
            f.Tick();f.Host.Children.AfterRemove=null;
            Check(MTAdView.ConnectRequests==requests&&f.Host.Children.Count==0,"BR-02 post-retirement eligibility/invalidation prevents Connect: "+mode);
            Check(native.Destroyed&&oldHandler.Destroyed&&oldHandler.Disconnected,"old owner retired even after withdrawal: "+mode);
            f.Host.IsVisible=true;parent.IsVisible=true;handler.MauiContext=new MauiContext(new Provider(f.Gate,f.Clock));f.Host.Handler=handler;
            f.Host.RaiseLoaded();f.Clock.Advance(120);Model.Drain();
            Check(MTAdView.ConnectRequests==requests&&f.Host.Children.Count==0,"show/attach/duplicate Loaded never retries spent aborted admission: "+mode);
            f.Host.RaiseUnloaded();f.Host.RaiseLoaded();
            Check(MTAdView.ConnectRequests==requests+1,"genuine epoch permits ordinary child: "+mode);f.Host.RaiseUnloaded();
        }
        Console.WriteLine("BR-02: 6 retirement eligibility/withdrawal identity variants passed");
    }
    static void ReentrantEpochs()
    {
        foreach(var mode in new[]{"unload-reload","readiness","unloaded","hidden-reload","hidden-readiness"})
        {
            var f=new Fixture();var old=f.Ad;var oldHandler=(Handler)old.Handler!;var native=(Android.Gms.Ads.AdView)oldHandler.PlatformView!;
            f.Fail();var stale=f.Clock.Tickets.Single();var requests=MTAdView.ConnectRequests;
            f.Host.Children.AfterRemove=_=>
            {
                // No assertions inside callbacks which production may swallow.
                if(mode.StartsWith("hidden"))f.Host.IsVisible=false;
                if(mode.Contains("readiness")){f.Gate.Pause();f.Gate.Resume();}
                else {f.Host.RaiseUnloaded();if(mode!="unloaded")f.Host.RaiseLoaded();}
            };
            f.Tick();f.Host.Children.AfterRemove=null;
            var active=mode=="unload-reload"||mode=="readiness";
            Check(native.Destroyed&&oldHandler.Destroyed&&oldHandler.Disconnected,"old retirement completes before epoch reconciliation: "+mode);
            Check(f.Host.Children.Count==(active?1:0)&&MTAdView.ConnectRequests==requests+(active?1:0),"BR-03 current epoch reconciled exactly once without reviving hidden/unloaded: "+mode);
            f.Clock.Enqueue(stale);old.Fail();old.LoadedAd();Model.Drain();
            Check(MTAdView.ConnectRequests==requests+(active?1:0),"stale old epoch cannot add Connect: "+mode);
            if(active)
            {
                Check(f.Ad!=old&&f.Host.HeightRequest==60,"new epoch pending geometry before any success");
                f.Fail();f.Clock.Advance(59);Model.Drain();Check(MTAdView.ConnectRequests==requests+1,"new epoch full delay");
                f.Clock.Advance(1);Model.Drain();Check(MTAdView.ConnectRequests==requests+2,"one fallback in new epoch");
                f.Fail();f.Host.RaiseLoaded();f.Tick();Check(MTAdView.ConnectRequests==requests+2,"no second fallback/refund in reconciled epoch");
            }
            f.Host.RaiseUnloaded();
        }
        foreach(var mode in new[]{"unload-reload","readiness","creation-failure"})
        {
            var f=new Fixture();f.Fail();var requests=MTAdView.ConnectRequests;var calls=0;
            Model.OnConnect=_=>
            {
                calls++;
                if(calls!=1)return;
                if(mode=="readiness"){f.Gate.Pause();f.Gate.Resume();}
                else {f.Host.RaiseUnloaded();f.Host.RaiseLoaded();}
                if(mode=="creation-failure")throw new Exception("old-epoch Connect failure after lifecycle transition");
            };
            f.Tick();Model.OnConnect=null;
            Check(calls==2&&f.Host.Children.Count==1&&MTAdView.ConnectRequests==requests+2,"epoch reconciliation after reentrant construction: "+mode);
            f.Fail();f.Tick();Check(MTAdView.ConnectRequests==requests+3,"new construction epoch retains one recovery: "+mode);
            f.Fail();f.Tick();Check(MTAdView.ConnectRequests==requests+3,"construction epoch does not refund budget: "+mode);f.Host.RaiseUnloaded();
        }
        Console.WriteLine("BR-03: 5 retirement and 3 construction epoch reconciliation variants passed");
    }
    static void QueueOrderings()
    {
        var queuedSuccess=new Fixture();queuedSuccess.Fail();var before=MTAdView.ConnectRequests;
        queuedSuccess.Ad.LoadedAd();queuedSuccess.Clock.Advance(60);Model.Drain();
        Check(MTAdView.ConnectRequests==before&&queuedSuccess.Host.HeightRequest==60,"success queued before timer cancels admission in FIFO order");queuedSuccess.Host.RaiseUnloaded();
        foreach(var queued in new[]{false,true})
        {
            var f=new Fixture();f.Fail();var old=f.Ad;var t=f.Clock.Tickets.Single();var requests=MTAdView.ConnectRequests;
            if(queued)f.Clock.Advance(60);
            old.LoadedAd();
            // Process success before the timer even when the timer was enqueued first.
            if(queued){var tick=Model.UI.Dequeue();Model.Drain();Model.UI.Enqueue(tick);}else Model.Drain();
            Check(t.Cancelled,"success invalidates pending/queued timer");f.Clock.Enqueue(t);f.Tick();
            Check(f.Ad==old&&MTAdView.ConnectRequests==requests&&f.Host.HeightRequest==60,"success wins admission");
            f.Fail();Check(f.Clock.Tickets.Count==2,"success cancellation does not spend budget");f.Clock.Advance(59);Model.Drain();Check(f.Ad==old,"fresh delay not old deadline");f.Clock.Advance(1);
            // Queue old callbacks behind the admission; guards must suppress geometry mutation.
            old.LoadedAd();old.Fail();Model.Drain();Check(f.Ad!=old&&f.Host.HeightRequest==60,"tick wins over queued old success/failure");
            f.Clock.Enqueue(f.Clock.Tickets.Last());Model.Drain();Check(MTAdView.ConnectRequests==requests+1,"repeated timer cannot readmit");f.Host.RaiseUnloaded();
        }
        foreach(var mode in new[]{"unload","readiness"})foreach(var queued in new[]{false,true})
        {
            var f=new Fixture();f.Fail();var old=f.Ad;var t=f.Clock.Tickets.Single();
            if(queued)f.Clock.Advance(60);
            old.Fail();old.LoadedAd();
            if(mode=="unload"){f.Host.RaiseUnloaded();f.Host.RaiseLoaded();}else{f.Gate.Pause();f.Gate.Pause();f.Gate.Resume();f.Gate.Resume();}
            var current=f.Ad;var requests=MTAdView.ConnectRequests;
            f.Clock.Enqueue(t);Model.Drain();Check(current!=old&&f.Ad==current&&f.Host.HeightRequest==60&&MTAdView.ConnectRequests==requests,"new epoch defeats queued old work: "+mode);
            Check(t.Cancelled,"epoch cancels timer");f.Fail();f.Tick();Check(MTAdView.ConnectRequests==requests+1,"genuine epoch restores one admission");f.Host.RaiseUnloaded();
        }
        Model.Queued=false;
        var inline=new Fixture();inline.Fail();var initialRequests=MTAdView.ConnectRequests;
        Model.OnConnect=ad=>{ad.Fail();inline.Host.RaiseLoaded();};inline.Tick();Model.OnConnect=null;
        Check(MTAdView.ConnectRequests==initialRequests+1&&inline.Clock.Tickets.Count==1&&inline.Host.HeightRequest==0,"synchronous failure/Loaded reentrancy cannot readmit");inline.Tick();Check(MTAdView.ConnectRequests==initialRequests+1,"inline failure has no retry loop");inline.Host.RaiseUnloaded();Model.Queued=true;
        var a=new Fixture(12);var b=new Fixture(0);a.Fail();b.Fail();var n=MTAdView.ConnectRequests;a.Tick();Check(MTAdView.ConnectRequests==n+1&&b.Host.HeightRequest==0,"hosts have independent deadlines");b.Tick();Check(MTAdView.ConnectRequests==n+2&&a.Host.Margin.Bottom==12&&b.Host.Margin.Bottom==0,"independent budgets and geometry");a.Host.RaiseUnloaded();b.Host.RaiseUnloaded();
        Console.WriteLine("Ordering: success-before/after enqueue, tick-before-old-events, 4 epoch cancellations, repeated tick and independent hosts passed");
    }
    static void SchedulerBoundary()
    {
        var scheduler=new BannerRecoveryScheduler();var called=false;
        Model.OffUI=true;
        IDisposable work;
        try{work=scheduler.Schedule(TimeSpan.Zero,()=>{Model.AssertUI();called=true;});}
        finally{Model.OffUI=false;}
        Check(!called&&Model.UI.Count==1,"real scheduler only dispatches UI work");work.Dispose();work.Dispose();Model.Drain();Check(called,"real scheduler callback executes via UI queue");
        var pending=scheduler.Schedule(TimeSpan.FromSeconds(60),()=>throw new Exception("cancelled callback ran"));pending.Dispose();pending.Dispose();Check(Model.UI.Count==0,"real delay cancellation does not queue callback");
        Console.WriteLine("Real scheduler: zero-delay dispatch and pending cancellation passed");
    }
    static void Exceptions()
    {
        foreach(var mode in new[]{"constructor","add","connect","remove","reentrant-unload"})
        {
            var f=new Fixture();var old=f.Ad;f.Fail();var requests=MTAdView.ConnectRequests;
            switch(mode)
            {
                case "constructor":MTAdView.FailCreation=true;break;
                case "add":Model.ThrowAdd=true;break;
                case "connect":Model.OnConnect=_=>throw new Exception("Connect failed");break;
                case "remove":Model.ThrowRemove=true;break;
                case "reentrant-unload":f.Host.Children.AfterRemove=_=>f.Host.RaiseUnloaded();break;
            }
            Model.Events.Clear();f.Tick();MTAdView.FailCreation=false;Model.OnConnect=null;
            if(mode=="reentrant-unload")Check(Model.Events.Count(e=>e=="native-destroy")==1,"reentrant unload retires exactly once");
            if(mode=="remove")Check(f.Host.Children.Count==1&&f.Ad==old&&MTAdView.ConnectRequests==requests,"removal error never adds alongside old");
            else Check(f.Host.Children.Count==0,"optional failure leaves empty host: "+mode);
            f.Host.RaiseLoaded();f.Clock.Advance(120);Model.Drain();
            Check(MTAdView.ConnectRequests==requests+(mode=="connect"?1:mode=="reentrant-unload"?1:0),"failure never refunds admission on duplicate Loaded: "+mode);
            f.Host.Children.AfterRemove=null;f.Host.RaiseUnloaded();
        }
        Console.WriteLine("Exceptions: constructor/add/Connect/remove/reentrant-unload passed");
    }
    static void Visibility()
    {
        foreach(var mode in new[]{"host","ancestor","handler","context","reparent"})
        {
            var f=new Fixture();var parent=new Grid();f.Host.Parent=parent;
            f.Fail();var ticket=f.Clock.Tickets.Single();f.Clock.Advance(60);
            var requests=MTAdView.ConnectRequests;
            var handler=f.Host.Handler!;
            switch(mode){case "host":f.Host.IsVisible=false;break;case "ancestor":parent.IsVisible=false;break;case "handler":f.Host.Handler=null;break;case "context":handler.MauiContext=null;break;case "reparent":f.Host.Parent=new Grid{IsVisible=false};break;}
            Model.Drain();Check(MTAdView.ConnectRequests==requests,"ineligible queued tick: "+mode);
            if(mode!="context")Check(ticket.Cancelled,"withdrawal cancels timer: "+mode);
            f.Host.IsVisible=true;parent.IsVisible=true;f.Host.Handler=handler;handler.MauiContext=new MauiContext(new Provider(f.Gate,f.Clock));f.Host.Parent=parent;
            f.Clock.Advance(120);Model.Drain();Check(MTAdView.ConnectRequests==requests,"show/attach does not retry: "+mode);
            f.Fail();Check(f.Clock.Tickets.Count==2,"new failure may schedule unused budget");f.Tick();Check(MTAdView.ConnectRequests==requests+1,"fresh full delay after eligibility");f.Host.RaiseUnloaded();
        }
        Console.WriteLine("Visibility: 5 withdrawal/queued-tick/resume cases passed");
    }

}
