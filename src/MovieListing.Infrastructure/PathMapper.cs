namespace MovieListing.Infrastructure;

/// <summary>
/// Translates the canonical folder paths stored in catalog.db (for example "D:\Films\Movie") to the
/// paths used on this host (for example "/films/Movie" inside a Linux container).
/// Mappings are configured as "canonical=local" pairs; hosts without mappings use paths unchanged.
/// </summary>
public sealed class PathMapper
{
    private readonly IReadOnlyList<Mapping> _mappings;

    public PathMapper(MovieListingOptions options) : this(options.PathMappings)
    {
    }

    public PathMapper(IEnumerable<string>? mappings)
    {
        var parsed = new List<Mapping>();
        if (mappings is not null)
        {
            foreach (var entry in mappings)
            {
                if (TryParseMapping(entry, out var mapping))
                {
                    parsed.Add(mapping);
                }
            }
        }

        // Longest canonical prefix first so a nested mapping wins over its parent.
        _mappings = parsed.OrderByDescending(m => m.Canonical.Length).ToList();
    }

    public bool HasMappings => _mappings.Count > 0;

    /// <summary>Identifies this mapping set for EF Core's per-context model cache.</summary>
    public string CacheKey => string.Join("|", _mappings.Select(m => m.Canonical + "=" + m.Local));

    /// <summary>Converts a path stored in the catalog to the path used on this host.</summary>
    public string ToPhysical(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return storedPath;
        }

        foreach (var mapping in _mappings)
        {
            if (TryGetRelative(storedPath, mapping.Canonical, StringComparison.OrdinalIgnoreCase, out var relative))
            {
                return mapping.ToLocal(relative);
            }
        }

        return storedPath;
    }

    /// <summary>Converts a local path (or an already canonical path) to the form stored in the catalog.</summary>
    public string ToCanonical(string localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath))
        {
            return localPath;
        }

        foreach (var mapping in _mappings)
        {
            if (TryGetRelative(localPath, mapping.Local, mapping.LocalComparison, out var relative))
            {
                return mapping.ToCanonical(relative);
            }
        }

        // Already in canonical form (for example typed in a container as D:\Films\Movies): normalise it.
        foreach (var mapping in _mappings)
        {
            if (TryGetRelative(localPath, mapping.Canonical, StringComparison.OrdinalIgnoreCase, out var relative))
            {
                return mapping.ToCanonical(relative);
            }
        }

        return localPath;
    }

    private static bool TryParseMapping(string? entry, out Mapping mapping)
    {
        mapping = null!;
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var text = entry.Trim();
        var separator = text.IndexOf('=');
        if (separator <= 0 || separator >= text.Length - 1)
        {
            return false;
        }

        var canonical = text[..separator].Trim().Trim('"');
        var local = text[(separator + 1)..].Trim().Trim('"');
        if (canonical.Length == 0 || local.Length == 0)
        {
            return false;
        }

        mapping = new Mapping(TrimTrailingSeparators(canonical), NormalizeLocalPrefix(local));
        return true;
    }

    private static string NormalizeLocalPrefix(string local)
    {
        var trimmed = TrimTrailingSeparators(local);
        if (trimmed.Length == 0)
        {
            return string.Empty; // File system root ("/").
        }

        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return trimmed;
        }
    }

    private static string TrimTrailingSeparators(string path)
    {
        var trimmed = path.Trim();
        var end = trimmed.Length;
        while (end > 0 && IsSeparator(trimmed[end - 1]))
        {
            end--;
        }

        return trimmed[..end];
    }

    private static bool TryGetRelative(string path, string prefix, StringComparison comparison, out string relative)
    {
        relative = string.Empty;
        var trimmedPath = TrimTrailingSeparators(path);
        var trimmedPrefix = TrimTrailingSeparators(prefix);

        if (trimmedPrefix.Length == 0)
        {
            // A root mapping ("/" or "\") covers every absolute path on that root.
            if (trimmedPath.Length > 0 && IsSeparator(trimmedPath[0]))
            {
                relative = trimmedPath.TrimStart('\\', '/');
                return true;
            }

            return false;
        }

        if (trimmedPath.Equals(trimmedPrefix, comparison))
        {
            return true;
        }

        if (trimmedPath.Length > trimmedPrefix.Length &&
            trimmedPath.StartsWith(trimmedPrefix, comparison) &&
            IsSeparator(trimmedPath[trimmedPrefix.Length]))
        {
            relative = trimmedPath[(trimmedPrefix.Length + 1)..];
            return true;
        }

        return false;
    }

    private static bool IsSeparator(char value) => value is '\\' or '/';

    private sealed record Mapping(string Canonical, string Local)
    {
        public StringComparison LocalComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        public string ToLocal(string relative)
        {
            if (relative.Length == 0)
            {
                return Local.Length == 0 ? Path.DirectorySeparatorChar.ToString() : Local;
            }

            var segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return Local.Length == 0 ? Path.DirectorySeparatorChar.ToString() : Local;
            }

            if (Local.Length == 0)
            {
                return Path.GetFullPath(Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, segments));
            }

            return Path.GetFullPath(Path.Combine([Local, .. segments]));
        }

        public string ToCanonical(string relative)
        {
            if (relative.Length == 0)
            {
                return Canonical;
            }

            var segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return Canonical;
            }

            var joined = string.Join('\\', segments);
            return Canonical.Length == 0 ? "\\" + joined : Canonical + "\\" + joined;
        }
    }
}
