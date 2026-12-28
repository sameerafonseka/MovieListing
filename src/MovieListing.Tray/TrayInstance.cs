namespace MovieListing.Tray;

/// <summary>
/// Per-session single-instance guard. A named auto-reset event lets a second launch ask the running tray app
/// to open the browser and then exit immediately.
/// </summary>
internal sealed class TrayInstance : IDisposable
{
    private const string MutexName = @"Local\MovieListing.Tray.SingleInstance";
    private const string OpenEventName = @"Local\MovieListing.Tray.Open";

    private readonly Mutex _mutex;
    private bool _disposed;

    private TrayInstance(Mutex mutex, EventWaitHandle openEvent, bool isPrimary)
    {
        _mutex = mutex;
        OpenEvent = openEvent;
        IsPrimary = isPrimary;
    }

    public bool IsPrimary { get; }

    public EventWaitHandle OpenEvent { get; }

    public static TrayInstance Acquire()
    {
        // Create the event before the mutex: a second launch can then always signal the primary, even during startup.
        var openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName);
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            return new TrayInstance(mutex, openEvent, createdNew);
        }
        catch
        {
            openEvent.Dispose();
            throw;
        }
    }

    public void SignalExistingInstance()
    {
        if (IsPrimary)
        {
            return;
        }

        try
        {
            OpenEvent.Set();
        }
        catch (ObjectDisposedException)
        {
            // The first instance is already shutting down.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsPrimary)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // The OS still releases the mutex when this process exits.
            }
        }

        _mutex.Dispose();
        OpenEvent.Dispose();
    }
}
