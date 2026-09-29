namespace ComunicadorInterno.Shared;

/// <summary>
/// Ensures one process instance; a second start signals the first to show its window.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly CancellationTokenSource _cts = new();
    private Action? _onActivate;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
        _ = Task.Run(WaitLoop);
    }

    public Action? OnActivate
    {
        get => _onActivate;
        set => _onActivate = value;
    }

    /// <returns>false if another instance is already running (and was asked to activate).</returns>
    public static bool TryAcquire(string name, out SingleInstanceGuard? guard)
    {
        var mutex = new Mutex(true, name + ".Mutex", out var createdNew);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");

        if (!createdNew)
        {
            try { showEvent.Set(); }
            finally
            {
                showEvent.Dispose();
                mutex.Dispose();
            }

            guard = null;
            return false;
        }

        guard = new SingleInstanceGuard(mutex, showEvent);
        return true;
    }

    private void WaitLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (_showEvent.WaitOne(500))
                    _onActivate?.Invoke();
            }
        }
        catch (ObjectDisposedException)
        {
            // shutting down
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _showEvent.Dispose();
        try { _mutex.ReleaseMutex(); } catch { /* already released */ }
        _mutex.Dispose();
        _cts.Dispose();
    }
}
