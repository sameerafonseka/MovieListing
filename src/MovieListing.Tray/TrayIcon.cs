using System.Drawing;

namespace MovieListing.Tray;

internal static class TrayIcon
{
    private const string ResourceName = "MovieListing.Tray.Resources.MovieListing.ico";

    public static Icon Load()
    {
        var assembly = typeof(TrayIcon).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is not null)
        {
            return new Icon(stream, SystemInformation.SmallIconSize);
        }

        return Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath)
            ?? (Icon)SystemIcons.Application.Clone();
    }
}
