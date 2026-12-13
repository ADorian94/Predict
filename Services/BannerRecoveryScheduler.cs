using Microsoft.Maui.ApplicationModel;

namespace Predict.Services;

// Scheduling boundary only. The callback always enters the UI queue.
internal interface IBannerRecoveryScheduler
{
    IDisposable Schedule(TimeSpan delay, Action callback);
}

internal sealed class BannerRecoveryScheduler : IBannerRecoveryScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action callback) => new Pending(delay, callback);

    private sealed class Pending : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly object sync = new();
        private bool completed;
        public Pending(TimeSpan delay, Action callback) => _ = Run(delay, callback);
        private async Task Run(TimeSpan delay, Action callback)
        {
            try
            {
                await Task.Delay(delay, cancellation.Token).ConfigureAwait(false);
                MainThread.BeginInvokeOnMainThread(callback);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine(error, "PredictAds banner delay"); }
            finally
            {
                lock (sync) { completed = true; cancellation.Dispose(); }
            }
        }
        public void Dispose()
        {
            lock (sync) { if (!completed) cancellation.Cancel(); }
        }
    }
}
