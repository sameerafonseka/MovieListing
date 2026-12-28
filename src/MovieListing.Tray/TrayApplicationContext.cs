using System.Diagnostics;
using MovieListing.Tray.Hosting;

namespace MovieListing.Tray;

/// <summary>Owns the notification-area icon and menu for the lifetime of the tray process.</summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int BrowserLaunchDebounceMilliseconds = 600;

    private readonly TrayWebHost _host;
    private readonly TrayLog _log;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly TrayOpenListener _listener;
    private readonly System.Windows.Forms.Timer _startupTimer;
    private long? _lastOpenTick;
    private bool _disposed;

    public TrayApplicationContext(TrayWebHost host, TrayInstance instance, TrayLog log)
    {
        _host = host;
        _log = log;

        _menu = new ContextMenuStrip { ShowImageMargin = false };

        var statusItem = new ToolStripMenuItem($"Running at {host.Url}") { Enabled = false };
        var openItem = new ToolStripMenuItem("Open MovieListing");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenBrowser();

        var openDataItem = new ToolStripMenuItem("Open app data folder");
        openDataItem.Click += (_, _) => OpenAppDataFolder();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();

        _menu.Items.Add(statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(openItem);
        _menu.Items.Add(openDataItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _icon = new NotifyIcon
        {
            Icon = TrayIcon.Load(),
            Text = "MovieListing",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.MouseClick += OnIconMouseClick;

        _listener = new TrayOpenListener(instance.OpenEvent, OnActivationRequested);

        // Open the browser once the message loop is running so any launch error can be shown normally.
        _startupTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _startupTimer.Tick += OnStartupTimerTick;
        _startupTimer.Start();
    }

    private void OnIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            OpenBrowser();
        }
    }

    private void OnActivationRequested() => OpenBrowser();

    private void OnStartupTimerTick(object? sender, EventArgs e)
    {
        _startupTimer.Stop();
        OpenBrowser();
    }

    private void OpenBrowser()
    {
        var now = Environment.TickCount64;
        if (_lastOpenTick is { } last && now - last < BrowserLaunchDebounceMilliseconds)
        {
            return;
        }

        _lastOpenTick = now;
        try
        {
            _log.Info($"Opening {_host.Url} in the default browser.");
            Process.Start(new ProcessStartInfo(_host.Url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Error("Could not open the default browser.", ex);
            ShowError($"MovieListing could not open your browser.\n\n{_host.Url}\n\n{ex.Message}");
        }
    }

    private void OpenAppDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_host.AppDataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _host.AppDataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _log.Error("Could not open the app data folder.", ex);
            ShowError($"MovieListing could not open its app data folder.\n\n{_host.AppDataDirectory}\n\n{ex.Message}");
        }
    }

    private void ExitApplication()
    {
        _log.Info("Exit selected from the tray menu.");
        ExitThread();
    }

    private void ShowError(string message)
    {
        MessageBox.Show(message, "MovieListing", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void ExitThreadCore()
    {
        Dispose(true);
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (disposing)
        {
            _startupTimer.Stop();
            _startupTimer.Dispose();

            _listener.Dispose();

            _icon.MouseClick -= OnIconMouseClick;
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }

        base.Dispose(disposing);
    }
}
