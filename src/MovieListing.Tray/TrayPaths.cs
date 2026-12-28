namespace MovieListing.Tray;

internal static class TrayPaths
{
    public static string AppDataDirectory
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("MovieListing__AppDataDirectory");
            var directory = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieListing")
                : configured;
            return Path.GetFullPath(directory);
        }
    }

    public static string LogDirectory => Path.Combine(AppDataDirectory, "logs");
}
