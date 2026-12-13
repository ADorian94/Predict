global using Microsoft.Maui.Controls;
using Predict.Services;
using Plugin.MauiMtAdmob.Controls;
void Check(bool ok,string message){if(!ok)throw new Exception("FAIL: "+message);}
if(args.Contains("--recovery")){RecoveryTests.Run();return;}
var b=new Backend(); var g=new AdsConsentCoordinator(b);
var host=new ConsentedBanner {HeightRequest=60,Margin=new Thickness(0,0,0,12),Handler=new Handler(new Provider(g))};
host.RaiseLoaded(); Check(host.Children.Count==0 && MTAdView.Created==0 && host.HeightRequest==0,"unready host must not construct banner");
g.Start(); b.Allowed=true; b.Update!(false); b.Init!();
Check(host.Children.Count==1 && MTAdView.Created==1 && host.HeightRequest==60,"ready creates one measurable banner");
var ad=(MTAdView)host.Children[0];
Check(ad.AdsId==AdUnits.Banner && BannerAdLifecycle.GetObserve(ad),"original unit and lifecycle observed");
ad.Fail(); Check(host.HeightRequest==0 && host.Margin==new Thickness(0),"actual load failure collapses original slot");
ad.LoadedAd(); Check(host.HeightRequest==60 && host.Margin==new Thickness(0,0,0,12),"native sender load restores original slot");
var handler=(Handler)ad.Handler!;var native=(Android.Gms.Ads.AdView)handler.PlatformView!;
if(args.Contains("--detach-during-remove")){
 host.Children.AfterRemove=child=>child.Handler?.DisconnectHandler();
 host.RaiseUnloaded();
 Check(native.Paused && native.Destroyed && handler.Destroyed && handler.Disconnected,"native resources and plugin subscriptions cleaned even if MAUI disconnects during removal");
 Check(native.Steps[0]=="remove" && !native.Steps.Contains("destroy-attached"),"native view must be detached before destruction");
 var count=native.Steps.Count;host.RaiseUnloaded();Check(native.Steps.Count==count,"repeated unload must be idempotent");
 Console.WriteLine("Disconnect-during-remove regression passed");return;
}
if(args.Contains("--unload-repro")){host.Handler!.MauiContext=null;host.RaiseUnloaded();Check(host.Children.Count==0 && native.Destroyed && handler.Disconnected,"Back/unload removes before disconnect even without parent context");Console.WriteLine("Back/unload regression: 1 passed, 0 failed");return;}
g.ShowPrivacyOptions();
Check(host.Children.Count==0 && native.Destroyed && native.Paused && handler.Destroyed && handler.Disconnected,"privacy removes native refresh and disconnects handler");
ad.LoadedAd(); Check(host.HeightRequest==0,"stale native event must not expand blocked slot");
b.Allowed=true; b.Privacy!(); Check(host.Children.Count==1 && MTAdView.Created==2,"allowed privacy callback recreates once");
host.RaiseUnloaded(); Check(host.Children.Count==0,"unloading tears down current banner");
g.Pause();g.Resume();Check(host.Children.Count==0,"unloaded host must not react to service events");
host.RaiseLoaded();Check(host.Children.Count==1 && host.HeightRequest==60,"recycled host restores height on load");
var failingNative=(Android.Gms.Ads.AdView)((MTAdView)host.Children[0]).Handler!.PlatformView!;
failingNative.ThrowOnPause=true;
g.Pause();
Check(host.Children.Count==0 && failingNative.Destroyed,"a native pause error must not strand banner refresh or app lifecycle");
MTAdView.FailCreation=true;
g.Resume(); Check(host.Children.Count==0,"banner SDK unavailable must leave app usable with empty slot");
MTAdView.FailCreation=false; g.Pause();g.Resume();Check(host.Children.Count==1,"later lifecycle can retry optional banner");
Console.WriteLine("Banner host tests: 9 passed, 0 failed (empty until ready; original units; failure/load restoration; native destroy; stale event; unload/recycle)");
RecoveryTests.Run();
sealed class Backend:IAdsConsentBackend {
 public bool Allowed;public bool CanRequestAds=>Allowed;public bool PrivacyOptionsRequired=>true;
 public Action<bool>? Update;public Action? Init,Privacy;
 public void RequestUpdate(Action<bool> d)=>Update=d;public void InitializeAds(Action d)=>Init=d;
 public void GatherConsent(Action d)=>d();public void ShowPrivacyOptions(Action d)=>Privacy=d;
 public void SetAdsEnabled(bool b){} public void ClearInterstitial(){}public void LoadInterstitial(){}public bool IsInterstitialLoaded()=>false;public void ShowInterstitial(Action d)=>d();
}
sealed class Provider(AdsConsentCoordinator gate, IBannerRecoveryScheduler? scheduler=null):IServiceProvider{public object? GetService(Type t)=>t==typeof(AdsConsentCoordinator)?gate:t==typeof(IBannerRecoveryScheduler)?scheduler:null;}
public sealed class Handler:Plugin.MauiMtAdmob.Interfaces.IMTAdViewHandler {
 public Handler(IServiceProvider? p=null){MauiContext=new MauiContext(p);PlatformView=new Android.Gms.Ads.AdView();}
 public MauiContext? MauiContext{get;set;}public object? PlatformView{get;private set;}public bool Destroyed,Disconnected;
 public VisualElement? VirtualView;
 public void Destroy(){Model.AssertUI();Destroyed=true;Model.Events.Add("plugin-destroy");}
 public void DisconnectHandler(){Model.AssertUI();Disconnected=true;PlatformView=null;if(VirtualView?.Handler==this)VirtualView.Handler=null;VirtualView=null;}
}
public sealed record MauiContext(IServiceProvider? Services);
namespace Microsoft.Extensions.DependencyInjection {public static class Extensions {public static T? GetService<T>(this IServiceProvider? p)=>p?.GetService(typeof(T)) is T t?t:default;}}
namespace Microsoft.Maui.ApplicationModel {public static class MainThread{public static void BeginInvokeOnMainThread(Action a){if(Model.Queued||Model.OffUI)Model.UI.Enqueue(a);else a();}}}
namespace Microsoft.Maui.Controls {
 public readonly record struct Thickness(double Left,double Top,double Right,double Bottom){public Thickness(double all):this(all,all,all,all){}}
 public readonly record struct LayoutOptions {public static LayoutOptions Fill=>new();}
 public sealed class BindableProperty {
  public object DefaultValue=false; public Action<BindableObject,object,object>? Changed;
  public static BindableProperty CreateAttached(string n,Type t,Type o,object d,Action<BindableObject,object,object>? propertyChanged=null)=>new(){DefaultValue=d,Changed=propertyChanged};
 }
 public class BindableObject {
  readonly Dictionary<BindableProperty,object> values=[];
  public object GetValue(BindableProperty p){Model.AssertUI();return values.GetValueOrDefault(p,p.DefaultValue);}
  public void SetValue(BindableProperty p,object v){Model.AssertUI();var old=GetValue(p);values[p]=v;p.Changed?.Invoke(this,old,v);}
 }
 public class VisualElement:BindableObject {
  public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
  public event EventHandler? HandlerChanged;
  private VisualElement? parent; public VisualElement? Parent{get{Model.AssertUI();return parent;}set{parent=value;PropertyChanged?.Invoke(this,new("Parent"));}}
  private bool visible=true;public bool IsVisible{get{Model.AssertUI();return visible;}set{visible=value;PropertyChanged?.Invoke(this,new("IsVisible"));}}
  private Handler? handler;public Handler? Handler{get{Model.AssertUI();return handler;}set{handler=value;if(value is not null)value.VirtualView=this;HandlerChanged?.Invoke(this,EventArgs.Empty);}}
  private double height; public double HeightRequest{get{Model.AssertUI();return height;}set{Model.AssertUI();height=value;}}
  private Thickness margin;public Thickness Margin{get{Model.AssertUI();return margin;}set{Model.AssertUI();margin=value;}}
  public LayoutOptions HorizontalOptions{get;set;}public LayoutOptions VerticalOptions{get;set;}
 }
 public class Grid:VisualElement {
  public Grid(){Children=new Children(this);} public Children Children{get;}
  public event EventHandler? Loaded,Unloaded;public void RaiseLoaded()=>Loaded?.Invoke(this,EventArgs.Empty);public void RaiseUnloaded()=>Unloaded?.Invoke(this,EventArgs.Empty);
 }
 public sealed class Children(Grid owner):System.Collections.ObjectModel.Collection<VisualElement>{
  protected override void InsertItem(int i,VisualElement item){Model.AssertUI();if(Model.ThrowAdd){Model.ThrowAdd=false;throw new Exception("add failed");}base.InsertItem(i,item);item.Parent=owner;if(item.Handler?.PlatformView is Android.Gms.Ads.AdView native)native.Attached=true;if(item is MTAdView ad)ad.Connect();}
  // MAUI Layout.RemoveAt mutates managed children/logical parent before OnRemove -> LayoutHandler.Remove -> ToPlatform.
  protected override void RemoveItem(int i){Model.AssertUI();if(Model.ThrowRemove){Model.ThrowRemove=false;throw new Exception("remove failed");}var child=this[i];child.Parent=null;Model.Events.Add("remove");base.RemoveItem(i);if(owner.Handler is not null){var h=child.Handler??throw new InvalidOperationException("MauiContext should have been set on parent.");var native=h.PlatformView as Android.Gms.Ads.AdView??throw new InvalidOperationException("Unable to convert child to platform view");native.Attached=false;native.Steps.Add("remove");}AfterRemove?.Invoke(child);}
  public Action<VisualElement>? AfterRemove;
 }
}
namespace Plugin.MauiMtAdmob.Extra {public enum BannerSize{Banner}public sealed class MTEventArgs:EventArgs{public string ErrorMessage=>"test";public int ErrorCode=>1;}}
namespace Plugin.MauiMtAdmob.Interfaces {public interface IMTAdViewHandler{void Destroy();}}
namespace Plugin.MauiMtAdmob.Controls {
 using Plugin.MauiMtAdmob.Extra;
 public sealed class MTAdView:VisualElement {
  public static int Created; public static bool FailCreation; public MTAdView(){if(FailCreation)throw new Exception("banner SDK unavailable");Created++;Handler=new Handler();}
  public string? AdsId{get;set;}public BannerSize AdSize{get;set;}
  public event EventHandler? AdsLoaded;public event EventHandler<MTEventArgs>? AdsFailedToLoad;
  public static int ConnectRequests,RefreshRequests;
  public bool RequestInFlight;
  public void Connect(){HeightRequest=0;if(RequestInFlight)return;RequestInFlight=true;ConnectRequests++;Model.Events.Add("connect");Model.OnConnect?.Invoke(this);}
  public int Subscribers=>(AdsLoaded?.GetInvocationList().Length??0)+(AdsFailedToLoad?.GetInvocationList().Length??0);
  public void Refresh(){RefreshRequests++;}
  public void LoadedAd(){RequestInFlight=false;HeightRequest=50;AdsLoaded?.Invoke(new object(),EventArgs.Empty);}
  public void Fail(){RequestInFlight=false;AdsFailedToLoad?.Invoke(new object(),new());}
 }
}
namespace Android.Gms.Ads {public sealed class AdView{public bool Destroyed,Paused,ThrowOnPause,Attached;public List<string> Steps=[];public object? AdListener{get;set;}public void Pause(){Model.AssertUI();Steps.Add("pause");if(ThrowOnPause)throw new Exception("native teardown unavailable");Paused=true;}public void Destroy(){Model.AssertUI();Model.Events.Add("native-destroy");Steps.Add(Attached?"destroy-attached":"destroy");Destroyed=true;}}}
namespace Android.Util {public static class Log{public static void Info(string tag,string message){}}}
