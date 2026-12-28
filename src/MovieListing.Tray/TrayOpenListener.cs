using System.Runtime.InteropServices;

namespace MovieListing.Tray;

/// <summary>
/// Waits on the single-instance activation event on a background thread and posts a private window message
/// so the browser is opened on the UI thread.
/// </summary>
internal sealed class TrayOpenListener : IDisposable
{
    private const int WmOpen = 0x8000 + 0x51;

    private readonly EventWaitHandle _openEvent;
    private readonly ManualResetEvent _shutdown = new(false);
    private readonly TrayMessageWindow _window;
    private readonly Thread _thread;
    private bool _disposed;

    public TrayOpenListener(EventWaitHandle openEvent, Action onOpen)
    {
        _openEvent = openEvent;
        _window = new TrayMessageWindow(onOpen);
        _window.CreateHandle(new CreateParams());

        _thread = new Thread(Listen)
        {
            IsBackground = true,
            Name = "MovieListing activation listener"
        };
        _thread.Start();
    }

    private void Listen()
    {
        var handles = new WaitHandle[] { _openEvent, _shutdown };
        while (true)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (signaled == 1)
            {
                break;
            }

            if (signaled == 0)
            {
                _window.RequestOpen();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Set();
        if (_thread.IsAlive)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _window.DestroyHandle();
        _shutdown.Dispose();
    }

    private sealed class TrayMessageWindow : NativeWindow
    {
        private readonly Action _onOpen;

        public TrayMessageWindow(Action onOpen)
        {
            _onOpen = onOpen;
        }

        public void RequestOpen()
        {
            if (Handle != IntPtr.Zero)
            {
                PostMessage(Handle, WmOpen, IntPtr.Zero, IntPtr.Zero);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmOpen)
            {
                _onOpen();
                return;
            }

            base.WndProc(ref m);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
