using MovieListing.Tray.Hosting;

namespace MovieListing.Tray;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var instance = TrayInstance.Acquire();
        if (!instance.IsPrimary)
        {
            // Opening the exe again while it runs simply opens the browser to the existing host.
            instance.SignalExistingInstance();
            return 0;
        }

        var log = new TrayLog(TrayPaths.LogDirectory);
        TrayWebHost? host = null;
        try
        {
            log.Info("Starting MovieListing tray host.");
            host = TrayWebHost.Start(log, args);
            log.Info($"Listening at {host.Url}. App data: {host.AppDataDirectory}.");

            using var context = new TrayApplicationContext(host, instance, log);
            Application.Run(context);
            log.Info("Tray message loop ended.");
            return 0;
        }
        catch (Exception ex)
        {
            log.Error("MovieListing could not start.", ex);
            MessageBox.Show(
                $"MovieListing could not start.\n\n{ex.Message}\n\nLog file:\n{log.FilePath}",
                "MovieListing",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (host is not null)
            {
                log.Info("Stopping the local web host.");
                host.Dispose();
                log.Info("MovieListing stopped.");
            }
        }
    }
}
