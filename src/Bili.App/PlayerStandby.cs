using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

// One hidden controller, owned by the UI thread. A player can be borrowed
// only after its old document has been replaced by a verified blank page.
internal sealed class PlayerStandby
{
    sealed class Slot(BrowserContext context)
    {
        public readonly BrowserContext Context = context;
        public readonly CancellationTokenSource Lifetime = new();
        public CoreWebView2Environment? Environment;
        public CoreWebView2Controller? Controller;
        public Task<bool> Ready = Task.FromResult(false);
        public long Deadline;
        public bool Recycled, LowMemory;
    }

    readonly DispatcherTimer expiry = new();
    readonly HashSet<Task> retiring = [];
    Slot? current;
    public int Reused { get; private set; }
    public int Warmed { get; private set; }
    public CoreWebView2Environment? ParkedEnvironment => current?.Environment;
    public bool Occupied => current != null;
    public int SecondsLeft => current == null ? 0 : (int)Math.Max(0, (current.Deadline - Environment.TickCount64 + 999) / 1000);
    public void LimitIdle(int seconds)
    {
        if (current is not { } slot || SecondsLeft <= seconds) return;
        slot.Deadline = Environment.TickCount64 + seconds * 1000L;
        if (expiry.Interval.TotalSeconds > seconds)
        {
            expiry.Stop();
            expiry.Interval = TimeSpan.FromSeconds(seconds);
            expiry.Start();
        }
    }

    public PlayerStandby() => expiry.Tick += CheckIdle;

    // Fast switches stay at normal priority. If the user is still browsing
    // two seconds later, reduce the blank browser's working-set target.
    void CheckIdle(object? sender, object args)
    {
        expiry.Stop();
        if (current is not { } slot)
            return;
        long remaining = slot.Deadline - Environment.TickCount64;
        if (remaining <= 0)
        {
            Discard();
            return;
        }
        if (!slot.LowMemory && slot.Ready.IsCompletedSuccessfully && slot.Controller != null)
            slot.LowMemory = SetMemoryTarget(slot.Controller, CoreWebView2MemoryUsageTargetLevel.Low);
        expiry.Interval = TimeSpan.FromMilliseconds(remaining);
        expiry.Start();
    }

    static bool SetMemoryTarget(CoreWebView2Controller controller, CoreWebView2MemoryUsageTargetLevel target)
    {
        try
        {
            controller.CoreWebView2.MemoryUsageTargetLevel = target;
            return true;
        }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { return false; }
    }

    Slot Reserve(BrowserContext context, TimeSpan duration)
    {
        Discard();
        current = new Slot(context) { Deadline = Environment.TickCount64 + (long)duration.TotalMilliseconds };
        expiry.Interval = TimeSpan.FromSeconds(2);
        expiry.Start();
        return current;
    }

    public void Preheat(BrowserContext context, nint window, TimeSpan duration)
    {
        if (Occupied || retiring.Count > 0)
            return;
        var slot = Reserve(context, duration);
        slot.Ready = CreateAsync(slot, window);
        _ = ObserveAsync(slot);
    }

    static async Task<bool> CreateAsync(Slot slot, nint window)
    {
        (slot.Environment, slot.Controller) = await slot.Context.OpenAsync(window, slot.Lifetime.Token);
        slot.Controller.CoreWebView2.IsMuted = true;
        return true;
    }

    public void Park(BrowserContext context, CoreWebView2Environment env, CoreWebView2Controller controller, TimeSpan duration)
    {
        var slot = Reserve(context, duration);
        slot.Environment = env;
        slot.Controller = controller;
        slot.Recycled = true;
        slot.Ready = ClearPageAsync(controller, slot.Lifetime.Token);
        _ = ObserveAsync(slot);
    }

    static async Task<bool> ClearPageAsync(CoreWebView2Controller controller, CancellationToken token)
    {
        var view = controller.CoreWebView2;
        const string blank = "about:blank";
        var cleared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? request = null;
        void Starting(WebView sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (request == null && e.Uri == blank && !e.IsRedirected)
                request = e.NavigationId;
            else
                e.Cancel = true;
        }
        void Completed(WebView sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.NavigationId == request)
                cleared.TrySetResult(e.IsSuccess && sender.Source == blank);
        }
        static void Block(WebView sender, CoreWebView2NewWindowRequestedEventArgs e) => e.Handled = true;
        view.NavigationStarting += Starting;
        view.NavigationCompleted += Completed;
        view.NewWindowRequested += Block;
        try
        {
            view.Navigate(blank);
            return await cleared.Task.WaitAsync(TimeSpan.FromMilliseconds(750), token);
        }
        finally
        {
            view.NavigationStarting -= Starting;
            view.NavigationCompleted -= Completed;
            view.NewWindowRequested -= Block;
        }
    }

    async Task ObserveAsync(Slot slot)
    {
        bool ready;
        try { ready = await slot.Ready; }
        catch (Exception) { ready = false; }
        if (!ready && current == slot)
            Discard();
    }

    public async Task<bool> AttachAsync(WebSurface host, BrowserContext context, nint window, CancellationToken token)
    {
        var slot = current;
        if (slot == null)
            return false;
        if (context != slot.Context || Environment.TickCount64 >= slot.Deadline)
        {
            Discard();
            return false;
        }
        bool ready;
        try
        {
            ready = await slot.Ready.WaitAsync(TimeSpan.FromMilliseconds(slot.Recycled ? 300 : 650), token);
        }
        catch (Exception) { ready = false; }
        token.ThrowIfCancellationRequested();
        if (slot != current)
            return false;
        if (!ready || slot.Environment == null || slot.Controller == null || Environment.TickCount64 >= slot.Deadline)
        {
            Discard();
            return false;
        }
        current = null;
        expiry.Stop();
        slot.Lifetime.Dispose();
        if (slot.LowMemory)
            SetMemoryTarget(slot.Controller, CoreWebView2MemoryUsageTargetLevel.Normal);
        bool attached = host.TryAttachPrepared(window, context, slot.Environment, slot.Controller);
#if BILI_QA
        if (!attached)
            host.MarkOpen?.Invoke("controller rejected");
        if (attached)
            host.MarkOpen?.Invoke(slot.Recycled ? "reused controller" : "preheated controller");
#endif
        if (attached)
        {
            if (slot.Recycled) Reused++;
            else Warmed++;
        }
        return attached;
    }

    public void Discard()
    {
        if (current is not { } slot)
            return;
        expiry.Stop();
        current = null;
        slot.Lifetime.Cancel();
        var closed = RetireAsync(slot);
        if (!closed.IsCompleted)
        {
            retiring.Add(closed);
            _ = ForgetWhenClosedAsync(closed);
        }
    }
    async Task ForgetWhenClosedAsync(Task closed)
    {
        await closed;
        retiring.Remove(closed);
    }
    static async Task RetireAsync(Slot slot)
    {
        try { await slot.Ready; }
        catch (Exception) { /* An incomplete warm-up has no user-facing failure. */ }
        try { slot.Controller?.Close(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        slot.Lifetime.Dispose();
    }

    public Task DrainAsync()
    {
        Discard();
        return Task.WhenAll(retiring);
    }
#if BILI_QA
    internal CoreWebView2Controller? ControllerForTest => current?.Controller;
    internal WebView? PreparedView => current?.Ready.IsCompletedSuccessfully == true && current.Ready.Result
        ? current.Controller?.CoreWebView2 : null;
#endif
}
