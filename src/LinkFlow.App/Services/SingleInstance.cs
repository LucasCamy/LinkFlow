namespace LinkFlow.App.Services;

/// <summary>
/// One UI per session. Named objects remain compatible with 3.2.6; mutex availability is never
/// interpreted as proof that its former process has finished shutting down.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly object _gate = new();
    private readonly ISingleInstanceRuntime _runtime;
    private readonly Func<TimeSpan, bool> _exitProof;
    private IDisposable? _subscription;
    private bool _disposed;

    public SingleInstance(string id) : this(new WindowsSingleInstanceRuntime(id),
        timeout => new AppProcessExit(id.EndsWith(".Sim", StringComparison.Ordinal)).WaitForOwnersExitAsync(timeout)
            .GetAwaiter().GetResult().Confirmed) { }

    internal SingleInstance(ISingleInstanceRuntime runtime, Func<TimeSpan, bool> exitProof)
    {
        _runtime = runtime;
        _exitProof = exitProof;
        IsFirstInstance = runtime.OwnsMutex;
    }

    public bool IsFirstInstance { get; }
    public void SignalActivate() { lock (_gate) { ObjectDisposedException.ThrowIf(_disposed, this); _runtime.SignalActivate(); } }
    public void SignalExit() { lock (_gate) { ObjectDisposedException.ThrowIf(_disposed, this); _runtime.SignalExit(); } }

    /// <summary>
    /// Compatibility wrapper after SignalExit: verifies process identities and OS absence, not the mutex.
    /// New callers should capture identities before signaling through AppProcessExit.
    /// </summary>
    public bool WaitForFirstInstanceExit(TimeSpan timeout)
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
        return _exitProof(timeout);
    }

    public void Listen(Action onActivate, Action onExit)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        ArgumentNullException.ThrowIfNull(onExit);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_subscription != null) throw new InvalidOperationException("Single-instance callbacks are already registered.");
            _subscription = _runtime.Listen(() => Invoke(onActivate), () => Invoke(onExit));
        }
    }

    private void Invoke(Action callback)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try { callback(); } catch { /* Do not terminate a ThreadPool callback for a subscriber failure. */ }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _subscription?.Dispose(); }
            finally { _runtime.Dispose(); }
        }
    }
}

internal interface ISingleInstanceRuntime : IDisposable
{
    bool OwnsMutex { get; }
    void SignalActivate();
    void SignalExit();
    IDisposable Listen(Action onActivate, Action onExit);
}

internal sealed class WindowsSingleInstanceRuntime : ISingleInstanceRuntime
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly EventWaitHandle _exit;
    private int _disposed;

    public WindowsSingleInstanceRuntime(string id)
    {
        if (id is not ("LinkFlow.App" or "LinkFlow.App.Sim")) throw new ArgumentException("Unknown application instance domain.", nameof(id));
        _mutex = new Mutex(initiallyOwned: false, $@"Local\{id}.Mutex");
        try
        {
            // createdNew is not ownership: an existing unowned/abandoned mutex is also available.
            OwnsMutex = AcquireOwnership(() => _mutex.WaitOne(0));
            _activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{id}.Activate");
            try { _exit = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{id}.Exit"); }
            catch { _activate.Dispose(); throw; }
        }
        catch
        {
            if (OwnsMutex) _mutex.ReleaseMutex();
            _mutex.Dispose();
            throw;
        }
    }

    public bool OwnsMutex { get; }
    internal static bool AcquireOwnership(Func<bool> tryAcquire)
    {
        try { return tryAcquire(); }
        catch (AbandonedMutexException) { return true; }
    }
    public void SignalActivate() => _activate.Set();
    public void SignalExit() => _exit.Set();
    public IDisposable Listen(Action onActivate, Action onExit)
    {
        RegisteredWaitHandle activate = ThreadPool.RegisterWaitForSingleObject(_activate,
            (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            var exit = ThreadPool.RegisterWaitForSingleObject(_exit,
                (_, _) => onExit(), null, Timeout.Infinite, executeOnlyOnce: true);
            return new Registration(activate, exit);
        }
        catch { activate.Unregister(null); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (OwnsMutex)
        {
            // Ownership is thread-affine; normal WPF construction/disposal both happen on its UI thread.
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _mutex.Dispose();
        _activate.Dispose();
        _exit.Dispose();
    }

    private sealed class Registration(RegisteredWaitHandle activate, RegisteredWaitHandle exit) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            activate.Unregister(null);
            exit.Unregister(null);
        }
    }
}
