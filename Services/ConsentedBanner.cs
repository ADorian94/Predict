using Microsoft.Extensions.DependencyInjection;
using Plugin.MauiMtAdmob.Controls;
using Plugin.MauiMtAdmob.Extra;
using System.Diagnostics.CodeAnalysis;

namespace Predict.Services;

// An empty slot, NOT an invisible MTAdView: ConnectHandler auto-loads in the free plugin.
public sealed class ConsentedBanner : Grid
{
    private AdsConsentCoordinator? consent;
    private MTAdView? banner;
    private double reservedHeight;
    private Thickness reservedMargin;
    private bool measured;
    private IBannerRecoveryScheduler scheduler = new BannerRecoveryScheduler();
    private IDisposable? recovery;
    private long epoch, timerGeneration, eligibilityGeneration;
    private bool loaded, ready, failed, spent, mutating, creationFailed, removing, reconciliationPending;
    private readonly List<VisualElement> visibilityAncestors = new();
    // Captured once and retained across failed removals, including framework handler changes.
    private Action? quiesceRetirement, completeRetirement;
    public ConsentedBanner()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }
    private void OnLoaded(object? sender, EventArgs args)
    {
        loaded = true;
        if (!measured)
        {
            reservedHeight = HeightRequest;
            reservedMargin = Margin;
            measured = true;
        }
        consent = Handler?.MauiContext?.Services.GetService<AdsConsentCoordinator>();
        if (consent is not null) { consent.Changed -= OnConsentChanged; consent.Changed += OnConsentChanged; }
        scheduler = Handler?.MauiContext?.Services.GetService<IBannerRecoveryScheduler>() ?? scheduler;
        WatchVisibility();
        UpdateBanner();
    }
    private void OnUnloaded(object? sender, EventArgs args)
    {
        UnwatchVisibility();
        loaded = false;
        ready = false;
        epoch++;
        CancelRecovery();
        if (consent is not null) consent.Changed -= OnConsentChanged;
        consent = null;
        RemoveBanner();
    }
    private void OnConsentChanged(object? sender, EventArgs args) => UpdateBanner();
    private void UpdateBanner()
    {
        var nowReady = loaded && consent?.IsReady == true;
        if (ready != nowReady)
        {
            ready = nowReady;
            epoch++;
            spent = false;
            creationFailed = false;
            failed = false;
            CancelRecovery();
        }
        if (mutating || removing) { reconciliationPending = true; return; }
        if (!nowReady) { RemoveBanner(); return; }
        if (banner is not null || creationFailed || !Eligible()) return;
        HeightRequest = reservedHeight;
        Margin = reservedMargin;
        var creationEpoch = epoch;
        mutating = true;
        try
        {
            banner = new MTAdView
            {
                AdsId = AdUnits.Banner,
                AdSize = BannerSize.Banner,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill
            };
            BannerAdLifecycle.SetObserve(banner, true);
            Children.Add(banner);
        }
        catch (Exception)
        {
            if (creationEpoch == epoch) creationFailed = true;
            System.Diagnostics.Trace.WriteLine("Optional banner unavailable", "PredictAds");
            RemoveBanner();
        }
        finally
        {
            // A reentrant real epoch transition also retires a just-created old owner.
            if (creationEpoch != epoch || !loaded || consent?.IsReady != true) RemoveBanner();
            mutating = false;
            DrainReconciliation();
        }
    }
    private void DrainReconciliation()
    {
        if (mutating || removing || !reconciliationPending) return;
        reconciliationPending = false;
        UpdateBanner(); // Current UI state/epoch, never the timer's captured epoch.
    }
    // Called only after lifecycle observation/parent guards and slot geometry, on UI.
    internal void OnBannerOutcome(MTAdView source, bool success)
    {
        if (!ReferenceEquals(banner, source) || !loaded || !ready) return;
        failed = !success;
        if (success) { CancelRecovery(); return; }
        if (spent || recovery is not null || !Eligible()) return;
        var generation = ++timerGeneration;
        var capturedEpoch = epoch;
        recovery = scheduler.Schedule(TimeSpan.FromSeconds(60), () =>
        {
            if (generation != timerGeneration) return;
            CancelRecovery();
            if (capturedEpoch != epoch || !Eligible() ||
                !failed || !ReferenceEquals(banner, source) || spent) return;
            // Commit before Remove/Add/Connect can reenter. Failure never refunds admission.
            spent = true;
            var admittedEligibility = eligibilityGeneration;
            mutating = true;
            try
            {
                var removed = RemoveBanner();
                if (removed && capturedEpoch == epoch)
                {
                    // Removal cancels its own timer, so use a separate withdrawal identity.
                    // Recheck after ALL teardown callbacks and before construction/Connect.
                    if (admittedEligibility != eligibilityGeneration || !Eligible() || banner is not null)
                        creationFailed = true; // An aborted admission is not a show/reattach retry.
                    else
                    {
                        failed = false;
                        reconciliationPending = true;
                    }
                }
            }
            finally
            {
                mutating = false;
                DrainReconciliation();
            }
        });
    }

    private bool Eligible()
    {
        if (!loaded || consent?.IsReady != true || Handler?.MauiContext is null) return false;
        // Explicit visibility only; neither failed parent nor pending child height is eligibility.
        for (VisualElement? visual = this; visual is not null; visual = visual.Parent as VisualElement)
            if (!visual.IsVisible) return false;
        return true;
    }

    private void WatchVisibility()
    {
        UnwatchVisibility();
        for (VisualElement? visual = this; visual is not null; visual = visual.Parent as VisualElement)
        {
            visibilityAncestors.Add(visual);
            visual.PropertyChanged += OnVisibilityChanged;
            visual.HandlerChanged += OnAttachmentChanged;
        }
    }
    private void UnwatchVisibility()
    {
        foreach (var visual in visibilityAncestors)
        {
            visual.PropertyChanged -= OnVisibilityChanged;
            visual.HandlerChanged -= OnAttachmentChanged;
        }
        visibilityAncestors.Clear();
    }
    private void OnVisibilityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == "Parent")
        {
            eligibilityGeneration++;
            CancelRecovery();
            WatchVisibility();
        }
        else if (args.PropertyName == nameof(IsVisible) && !Eligible())
        {
            eligibilityGeneration++;
            CancelRecovery();
        }
    }
    private void OnAttachmentChanged(object? sender, EventArgs args)
    {
        if (!Eligible())
        {
            eligibilityGeneration++;
            CancelRecovery();
        }
    }

    private void CancelRecovery()
    {
        timerGeneration++;
        var pending = recovery;
        recovery = null;
        pending?.Dispose();
    }

#if ANDROID
    [DynamicDependency("Destroy", "Plugin.MauiMtAdmob.Platforms.Android.MTAdViewHandler", "Plugin.MauiMtAdmob")]
#endif
    private bool RemoveBanner()
    {
        if (removing) { reconciliationPending = true; return false; }
        removing = true;
        try { return RemoveBannerCore(); }
        finally { removing = false; DrainReconciliation(); }
    }
    private bool RemoveBannerCore()
    {
        if (banner is not null)
        {
            var old = banner;
            CancelRecovery();
            CaptureRetirement(old);
            BannerAdLifecycle.SetObserve(old, false);
            // MAUI's synchronous LayoutHandler.Remove calls child.ToPlatform().
            // Keep the child's handler/platform view intact until that has completed.
            try { Children.Remove(old); }
            catch (Exception error)
            {
                // Retain ownership and block a new Connect if framework removal failed.
                System.Diagnostics.Trace.WriteLine(error, "PredictAds banner removal failed");
                quiesceRetirement!();
                HeightRequest = 0;
                Margin = new Thickness(0);
                return false;
            }
            banner = null;
            quiesceRetirement!();
            completeRetirement!();
            quiesceRetirement = completeRetirement = null;
        }
        HeightRequest = 0;
        Margin = new Thickness(0);
        return true;
    }
    private void CaptureRetirement(MTAdView old)
    {
        if (quiesceRetirement is not null) return;
        var handler = old.Handler;
        var pluginRetired = false;
#if ANDROID
        var native = handler?.PlatformView as Android.Gms.Ads.AdView;
        var paused = false;
        var listenerCleared = false;
#endif
        quiesceRetirement = () =>
        {
#if ANDROID
            if (native is not null)
            {
                if (!paused) paused = Teardown(() => native.Pause());
                if (!listenerCleared) listenerCleared = Teardown(() => native.AdListener = null!);
            }
#endif
            // Pinned plugin Destroy only unsubscribes singleton events. Keep the
            // captured handler/platform for ToPlatform until collection removal succeeds.
            if (!pluginRetired) pluginRetired = Teardown(() => handler?.GetType().GetMethod("Destroy", Type.EmptyTypes)?.Invoke(handler, null));
        };
        completeRetirement = () =>
        {
#if ANDROID
            if (native is not null) Teardown(() => native.Destroy());
#endif
            Teardown(() => handler?.DisconnectHandler());
        };
    }
    private static bool Teardown(Action action)
    {
        try { action(); return true; }
        catch (Exception) { System.Diagnostics.Trace.WriteLine("Optional banner teardown unavailable", "PredictAds"); return false; }
    }
}
