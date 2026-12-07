using System.Text;

namespace RuntimeLab.Storage;

/// <summary>One problem found before engine initialization. Severity is "error" (initialization would fail) or "warning".</summary>
public sealed record ContentPreflightIssue(string Severity, string Code, string Path, string Message);

public sealed record Ts1ContentPreflightResult(
    bool Ok, string BasePath, string UserPath, string? ContentRoot, bool CaseSensitive,
    IReadOnlyList<ContentPreflightIssue> Issues)
{
    public string Summary()
    {
        var text = new StringBuilder(Ok ? "TS1 content preflight passed" : "TS1 content preflight failed");
        foreach (var issue in Issues) text.Append($"\n  [{issue.Severity}] {issue.Code} {issue.Path}: {issue.Message}");
        return text.ToString();
    }
}

/// <summary>
/// DF-INIT-01: checks, before FreeSO's Content.Init, the files the TS1 engine opens directly by path
/// (see docs/ASSET_PIPELINE.md §3). Read-only; reads at most a few header bytes per file.
/// Exact-case matching is used by default on non-Windows hosts (Android is case-sensitive) and can be
/// forced on Windows to validate a workspace before it is synced to a device.
/// </summary>
public static class Ts1ContentPreflight
{
    // Opened directly by path in FreeSO TS1 mode (WorldGlobalProvider, WorldFloorProvider, WorldWallProvider,
    // TS1NeighbourProvider). Missing any of them makes Content.Init throw.
    public static readonly string[] RequiredBaseFiles =
    [
        "GameData/Global/Global.far",
        "GameData/floors.iff",
        "GameData/walls.iff",
        "GameData/Build.iff",
        "GameData/Objects/Objects.far",
    ];

    // Read by TS1NeighbourProvider.InitSpecific for every neighbourhood (relative to UserData[N]).
    public static readonly string[] RequiredNeighborhoodFiles =
    [
        "Neighborhood.iff",
        "LotLocations.iff",
        "LotZoning.iff",
        "StreetNames.iff",
        "Houses/NeighborhoodDesc.iff",
        "Houses/STDesc.iff",
    ];

    public const string RequiredCompiledContent = "Content/OGL/Effects/2DWorldBatch.xnb";

    // Additional compiled shaders/fonts opened by DayframeAndroidWorldGame.LoadContent and WorldContent.LoadEffects (ANDROID-01 A-6).
    public static readonly string[] RequiredAndroidEffects =
    [
        "Effects/2DWorldBatch.xnb",
        "Effects/MSDFFont.xnb",
        "Effects/VitaboyiOS.xnb",
        // No "Effects/WorldBatch.xnb": nothing loads it and the build never produces it (the world effect is 2DWorldBatch).
        "Effects/GrassShader.xnb",
    ];

    public static readonly string[] RequiredAndroidFonts =
    [
        "Content/Fonts/mobile.xnb",
        "Content/Fonts/trebuchet.xnb",
    ];

    /// <summary>
    /// DF-ANDROID-01 (FX-A1): validates the compiled .xnb effects (allowing Content/iOS fallback for effects)
    /// and fonts required by the Android host before LoadContent / Content.Init.
    /// </summary>
    public static IReadOnlyList<ContentPreflightIssue> CheckAndroidCompiledAssets(string contentRoot, bool caseSensitive = true, bool allowIosFallback = true)
    {
        var issues = new List<ContentPreflightIssue>();
        if (string.IsNullOrWhiteSpace(contentRoot) || !Directory.Exists(contentRoot))
        {
            issues.Add(new("error", "COMPILED_CONTENT_MISSING", contentRoot ?? "", "Compiled content root does not exist."));
            return issues;
        }

        foreach (var eff in RequiredAndroidEffects)
        {
            var oglRel = "Content/OGL/" + eff;
            var oglLookup = Resolve(contentRoot, oglRel, out var oglActual);
            if (oglLookup == Lookup.Found || (!caseSensitive && oglLookup == Lookup.CaseMismatch))
                continue;

            if (allowIosFallback)
            {
                var iosRel = "Content/iOS/" + eff;
                var iosLookup = Resolve(contentRoot, iosRel, out _);
                if (iosLookup == Lookup.Found || (!caseSensitive && iosLookup == Lookup.CaseMismatch))
                    continue;
            }

            if (oglLookup == Lookup.CaseMismatch)
                issues.Add(new("error", "CASE_MISMATCH", oglActual!, $"Expected exact name '{oglRel}'."));
            else
                issues.Add(new("error", "COMPILED_CONTENT_MISSING", oglRel,
                    $"Required compiled effect '{eff}' not found under Content/OGL{(allowIosFallback ? " or Content/iOS" : "")}."));
        }

        foreach (var fontRel in RequiredAndroidFonts)
        {
            var lookup = Resolve(contentRoot, fontRel, out var actual);
            if (lookup == Lookup.Missing)
                issues.Add(new("error", "COMPILED_CONTENT_MISSING", fontRel, $"Required compiled font '{fontRel}' not found."));
            else if (lookup == Lookup.CaseMismatch)
                issues.Add(new(caseSensitive ? "error" : "warning", "CASE_MISMATCH", actual!, $"Expected exact name '{fontRel}'."));
        }

        return issues;
    }

    public static Ts1ContentPreflightResult Check(string basePath, string userPath, string? contentRoot = null, bool? caseSensitive = null)
    {
        var exact = caseSensitive ?? !OperatingSystem.IsWindows();
        var issues = new List<ContentPreflightIssue>();
        void Add(string severity, string code, string path, string message) => issues.Add(new(severity, code, path, message));
        // A case mismatch counts as present only where the host filesystem is case-insensitive.
        bool Exists(string root, string relative) => Resolve(root, relative, out _) switch
        {
            Lookup.Found => true,
            Lookup.CaseMismatch => !exact,
            _ => false,
        };

        if (!Directory.Exists(basePath))
        {
            Add("error", "BASE_MISSING", basePath, "TS1 base path (StartupPath/TS1HybridPath) does not exist.");
            return Finish();
        }

        foreach (var relative in RequiredBaseFiles)
            CheckFile(basePath, relative, "base");

        // Neighbourhood 0: FreeSO reads it from the user dir and seeds the user dir from the base path when absent.
        var userHasNeighborhood = Exists(userPath, "UserData");
        var neighborhoodRoot = userHasNeighborhood ? userPath : basePath;
        var neighborhoodLabel = userHasNeighborhood ? "user" : "base (seed source)";
        if (!userHasNeighborhood && !Directory.Exists(userPath))
            Add("warning", "USER_DIR_MISSING", userPath, "User dir does not exist yet; FreeSO will create it and seed UserData from the base path.");
        foreach (var relative in RequiredNeighborhoodFiles)
            CheckFile(neighborhoodRoot, "UserData/" + relative, neighborhoodLabel);

        if (contentRoot != null)
        {
            var lookup = Resolve(contentRoot, RequiredCompiledContent, out var actual);
            if (lookup == Lookup.Missing)
                Add("error", "COMPILED_CONTENT_MISSING", Path.Combine(contentRoot, RequiredCompiledContent),
                    "Compiled Simitone/FreeSO content (.xnb shaders) not found; build Simitone.Windows (scripts/Invoke-Baseline.ps1 -Target launcher).");
            else if (lookup == Lookup.CaseMismatch)
                Add(exact ? "error" : "warning", "CASE_MISMATCH", actual!, $"Expected exact name '{RequiredCompiledContent}'.");
        }

        // Non-fatal but behaviour-changing content.
        var anyCase = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        if (!Exists(basePath, "GameData/Roofs")
            || !Directory.EnumerateFiles(Path.Combine(basePath, "GameData", "Roofs"), "*.bmp", anyCase).Any())
            Add("warning", "ROOFS_MISSING", "GameData/Roofs", "No roof bitmaps; roofs fall back to a solid colour.");
        if (!Exists(basePath, "TemplateUserData"))
            Add("warning", "TEMPLATES_MISSING", "TemplateUserData", "Lot reset/bulldoze templates unavailable.");
        var patchDir = Path.Combine(neighborhoodRoot, "UserData", "Patch");
        if (Directory.Exists(patchDir) && Directory.EnumerateFiles(patchDir, "*.FAM", anyCase).Any())
            Add("warning", "UNLEASHED_IMPORT_WRITES", "UserData/Patch",
                "Patch/*.FAM present: the Unleashed importer will write Characters/, Houses/ and Neighborhood.iff in the user dir on the next load, then move each imported file to Patch/Imported/ (DF-DATA-01, DF-DATA-03).");
        return Finish();

        void CheckFile(string root, string relative, string where)
        {
            switch (Resolve(root, relative, out var actual))
            {
                case Lookup.Missing:
                    Add("error", "REQUIRED_FILE_MISSING", relative, $"Required by the TS1 engine; not found in {where} ({root}).");
                    return;
                case Lookup.CaseMismatch:
                    Add(exact ? "error" : "warning", "CASE_MISMATCH", relative,
                        $"Found as '{Path.GetRelativePath(root, actual!).Replace('\\', '/')}'; the engine opens the exact name, which fails on case-sensitive filesystems (Android).");
                    if (exact) return;
                    break;
            }
            var full = Path.Combine(root, relative);
            var problem = HeaderProblem(full);
            if (problem != null) Add("error", "INVALID_HEADER", relative, problem);
        }

        Ts1ContentPreflightResult Finish() => new(!issues.Any(x => x.Severity == "error"), basePath, userPath, contentRoot, exact, issues);
    }

    private enum Lookup { Found, CaseMismatch, Missing }

    /// <summary>Walks each path segment, comparing directory entries ordinally (exact case) and then ignoring case.</summary>
    private static Lookup Resolve(string root, string relative, out string? actual)
    {
        actual = null;
        if (!Directory.Exists(root)) return Lookup.Missing;
        var current = root;
        var mismatch = false;
        foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            string? match = null, loose = null;
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var name = Path.GetFileName(entry);
                if (string.Equals(name, segment, StringComparison.Ordinal)) { match = entry; break; }
                if (loose == null && string.Equals(name, segment, StringComparison.OrdinalIgnoreCase)) loose = entry;
            }
            if (match == null && loose != null) { match = loose; mismatch = true; }
            if (match == null) return Lookup.Missing;
            current = match;
        }
        actual = current;
        return mismatch ? Lookup.CaseMismatch : Lookup.Found;
    }

    private static string? HeaderProblem(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[16];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (path.EndsWith(".far", StringComparison.OrdinalIgnoreCase))
                return read >= 8 && header[..8].SequenceEqual("FAR!byAZ"u8) ? null : "Not a FAR1 archive (expected 'FAR!byAZ').";
            if (path.EndsWith(".iff", StringComparison.OrdinalIgnoreCase))
                return read >= 11 && header[..11].SequenceEqual("IFF FILE 2."u8) ? null : "Not an IFF 2.x file.";
            return null;
        }
        catch (IOException e) { return "Unreadable: " + e.Message; }
        catch (UnauthorizedAccessException e) { return "Unreadable: " + e.Message; }
    }
}
