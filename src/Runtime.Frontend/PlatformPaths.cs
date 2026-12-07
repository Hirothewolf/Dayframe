namespace RuntimeLab.Frontend;

/// <summary>
/// Cross-platform default path resolution for zero-argument desktop launches
/// (Windows %LocalAppData%/Dayframe, Linux $XDG_DATA_HOME/dayframe or ~/.local/share/dayframe,
/// and Content/ adjacent to the executable).
/// </summary>
internal static class PlatformPaths
{
    public static string ResolveDefaultWorkspace()
    {
        var envOverride = Environment.GetEnvironmentVariable("DAYFRAME_WORKSPACE");
        if (!string.IsNullOrWhiteSpace(envOverride))
            return Path.GetFullPath(envOverride.Trim().Trim('"'));

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                return Path.Combine(localAppData, "Dayframe");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Dayframe");
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "Dayframe");
        }

        // Linux / BSD (XDG Base Directory Specification)
        var xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgData) && Path.IsPathRooted(xdgData))
            return Path.Combine(xdgData, "dayframe");

        var unixHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(unixHome))
            unixHome = Environment.GetEnvironmentVariable("HOME") ?? ".";
        return Path.Combine(unixHome, ".local", "share", "dayframe");
    }

    public static string ResolveDefaultOutputDirectory(string workspaceRoot) =>
        Path.Combine(Path.GetFullPath(workspaceRoot), "logs", "last-run");

    public static string ResolveAssetDirectory()
    {
        var envOverride = Environment.GetEnvironmentVariable("DAYFRAME_ASSETS");
        if (!string.IsNullOrWhiteSpace(envOverride))
        {
            var full = Path.GetFullPath(envOverride.Trim().Trim('"'));
            if (HasPreparedContent(full)) return full;
        }

        var candidates = new[]
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory
        };

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var full = Path.GetFullPath(raw);
            if (HasPreparedContent(full)) return full;
        }

        // Fallback to AppContext.BaseDirectory so preflight/error message points to the expected binary folder.
        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    public static bool HasPreparedContent(string assetDirectory)
    {
        if (string.IsNullOrWhiteSpace(assetDirectory) || !Directory.Exists(assetDirectory))
            return false;
        return File.Exists(Path.Combine(assetDirectory, "Content", "OGL", "Effects", "2DWorldBatch.xnb"))
            && File.Exists(Path.Combine(assetDirectory, "Content", "Fonts", "mobile.xnb"));
    }

    public static bool HasInstallerContent(string assetDirectory)
    {
        if (string.IsNullOrWhiteSpace(assetDirectory) || !Directory.Exists(assetDirectory))
            return false;
        return File.Exists(Path.Combine(assetDirectory, "Content", "Fonts", "mobile.xnb"))
            && File.Exists(Path.Combine(assetDirectory, "Content", "OGL", "Effects", "MSDFFont.xnb"));
    }
}
