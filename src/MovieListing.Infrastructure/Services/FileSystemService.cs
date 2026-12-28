using System.Diagnostics;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Services;

public sealed class FileSystemService : IFileSystemService
{
    public bool SupportsLocalFileActions { get; } = DetectLocalFileActions();

    public Task<FolderBrowseResult> BrowseAsync(string? path, CancellationToken ct = default) => Task.Run(() => Browse(path), ct);

    public Task<bool> OpenFolderInExplorerAsync(string folderPath)
    {
        try
        {
            if (!SupportsLocalFileActions || !Directory.Exists(folderPath))
            {
                return Task.FromResult(false);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                UseShellExecute = OperatingSystem.IsWindows()
            };
            startInfo.ArgumentList.Add(folderPath);
            Process.Start(startInfo);
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task<VideoOpenResult> OpenVideoAsync(string videoFilePath)
    {
        try
        {
            if (!SupportsLocalFileActions)
            {
                return Task.FromResult(VideoOpenResult.Failed);
            }

            if (string.IsNullOrWhiteSpace(videoFilePath) || !File.Exists(videoFilePath))
            {
                return Task.FromResult(VideoOpenResult.Missing);
            }

            var extension = Path.GetExtension(videoFilePath);
            if (!FileConventions.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return Task.FromResult(VideoOpenResult.Failed);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = videoFilePath,
                UseShellExecute = true
            };
            using var process = Process.Start(startInfo);
            return Task.FromResult(VideoOpenResult.Opened);
        }
        catch
        {
            return Task.FromResult(VideoOpenResult.Failed);
        }
    }

    private static bool DetectLocalFileActions()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            return true;
        }

        // A Linux desktop session can open files with xdg-open; a headless container cannot.
        return OperatingSystem.IsLinux() &&
               (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));
    }

    private static FolderBrowseResult Browse(string? path)
    {
        var drives = new List<string>();
        try
        {
            drives.AddRange(DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => d.RootDirectory.FullName));
        }
        catch
        {
            // Drive enumeration is best-effort. Manual path entry still works.
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return new FolderBrowseResult { Drives = drives };
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new FolderBrowseResult { Drives = drives, Error = "That path is not valid." };
        }

        if (!Directory.Exists(fullPath))
        {
            return new FolderBrowseResult { Drives = drives, Error = "That folder does not exist or is not available." };
        }

        var directories = new List<FolderEntry>();
        try
        {
            foreach (var info in new DirectoryInfo(fullPath).EnumerateDirectories())
            {
                if (info.Attributes.HasFlag(FileAttributes.Hidden) ||
                    info.Attributes.HasFlag(FileAttributes.System) ||
                    info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                directories.Add(new FolderEntry(info.Name, info.FullName));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new FolderBrowseResult
            {
                CurrentPath = fullPath,
                ParentPath = Directory.GetParent(fullPath)?.FullName,
                Drives = drives,
                Error = "This folder cannot be read. Try another folder or enter the path directly."
            };
        }

        directories.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        return new FolderBrowseResult
        {
            CurrentPath = fullPath,
            ParentPath = Directory.GetParent(fullPath)?.FullName,
            Directories = directories,
            Drives = drives
        };
    }
}
