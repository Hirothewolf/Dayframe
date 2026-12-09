using System.IO.Compression;
using FSO.Client.GameContent;
using RuntimeLab.Storage;

namespace RuntimeLab.Frontend;

internal enum InstallerSourceKind
{
    MediaFolder = 0,
    MediaZip = 1,
    InstalledFolder = 2
}

internal sealed record DetectedSourceItem(
    InstallerSourceKind Kind,
    string Path,
    string TitleKey,
    string SubtitleKey,
    int DiscCount);

internal sealed class InstallerComponentOption
{
    public string Id { get; init; } = "";
    public string DisplayName { get; set; } = "";
    public string? DisplayNameKey { get; init; }
    public string[] GroupNames { get; init; } = [];
    public long ExpandedBytes { get; init; }
    public bool Required { get; init; }
    public bool Present { get; init; }
    public bool Selected { get; set; }
    public bool IsExpansion { get; init; }
}

internal sealed record InstallerAnalysisResult(
    InstallerSourceKind Kind,
    string SourcePath,
    bool IsCompleteCollection,
    int DiscCount,
    int PresentExpansionCount,
    bool HasMissingOptional,
    long SharedExpansionBytes,
    int TotalSourceFiles,
    long AvailableDiskBytes,
    IReadOnlyList<InstallerComponentOption> Components,
    InstallShieldCabinetInfo? Cabinet);

internal sealed class InstallerProgressSnapshot
{
    public int PhaseIndex; // 0: copying, 1: verifying, 2: profile/neighborhoods, 3: finalizing
    public long BytesDone;
    public long BytesTotal;
    public int FilesDone;
    public int FilesTotal;
    public float Fraction;
    public bool Cancelling;
}

internal sealed record InstallerCompletedSummary(
    string SessionId,
    int ImportedFiles,
    long ImportedBytes,
    int SkippedEntries,
    string LanguageTag,
    IReadOnlyList<string> Warnings);

/// <summary>
/// DF-INST-02: Read-only source discovery, inspection, disk-space math and import orchestration for the desktop installer.
/// Never modifies or executes anything in the source path; all errors map to player-friendly i18n keys.
/// </summary>
internal static class InstallerBackend
{
    private sealed record ComponentSpec(
        string Id,
        string? NameKey,
        string? FixedName,
        bool Required,
        bool IsExpansion,
        string[] Groups);

    private static readonly ComponentSpec[] MediaComponentSpecs =
    [
        new("base",   "@inst.s4.comp.base",  null,           true,  false,
            ["GameData_ALL_Recursive", "GameData_ALL_Ranger", "UIGraphics", "Downloads", "UserData", "UserData2", "TemplateUserData", "TemplateNPCs"]),
        new("sound",  "@inst.s4.comp.sound", null,           false, false, ["SoundData_SimsSounds"]),
        new("music",  "@inst.s4.comp.music", null,           false, false, ["Music_ALL_Recursive"]),
        new("ep1",    null,                  "Livin' Large", false, true,  ["ExpansionPack1"]),
        new("ep2",    null,                  "House Party",  false, true,  ["ExpansionPack2"]),
        new("ep3",    null,                  "Hot Date",     false, true,  ["ExpansionPack3", "TemplateDowntown"]),
        new("ep4",    null,                  "Vacation",     false, true,  ["ExpansionPack4", "TemplateVacation"]),
        new("ep5",    null,                  "Unleashed",    false, true,  ["ExpansionPack5", "TemplateCommunity", "TemplateFamilyUnleashed"]),
        new("ep6",    null,                  "Superstar",    false, true,  ["ExpansionPack6", "TemplateStudiotown"]),
        new("ep7",    null,                  "Makin' Magic", false, true,  ["ExpansionPack7", "TemplateMagictown"]),
        new("deluxe", null,                  "Deluxe",       false, true,  ["ExpansionPackGOLD"])
    ];

    public static List<DetectedSourceItem> DetectSources(string workspaceRoot, CancellationToken ct)
    {
        var results = new List<DetectedSourceItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddMediaFolder(string candidate)
        {
            if (ct.IsCancellationRequested || results.Count >= 4) return;
            try
            {
                if (!Directory.Exists(candidate)) return;
                var full = Path.GetFullPath(candidate);
                if (!seen.Add(full)) return;
                string? setupDir = null;
                if (File.Exists(Path.Combine(full, "Setup", "data1.hdr")) && File.Exists(Path.Combine(full, "Setup", "data1.cab")))
                    setupDir = Path.Combine(full, "Setup");
                else if (File.Exists(Path.Combine(full, "data1.hdr")) && File.Exists(Path.Combine(full, "data1.cab")))
                    setupDir = full;
                if (setupDir == null) return;

                int discs = 0;
                for (int i = 1; i <= 10; i++)
                {
                    if (File.Exists(Path.Combine(setupDir, $"data{i}.cab"))) discs++;
                }
                results.Add(new DetectedSourceItem(
                    InstallerSourceKind.MediaFolder,
                    full,
                    "@inst.s2.detected_media_title",
                    "@inst.s2.detected_media_desc",
                    Math.Max(1, discs)));
            }
            catch { }
        }

        void TryAddInstalledFolder(string candidate)
        {
            if (ct.IsCancellationRequested || results.Count >= 4) return;
            try
            {
                if (!Directory.Exists(candidate)) return;
                var full = Path.GetFullPath(candidate);
                if (!seen.Add(full)) return;
                var gameDataDir = Path.Combine(full, "GameData");
                if (Directory.Exists(gameDataDir)
                    && File.Exists(Path.Combine(full, "UserData", "Neighborhood.iff"))
                    && Directory.EnumerateFiles(gameDataDir, "*.far", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true }).Any())
                {
                    results.Add(new DetectedSourceItem(
                        InstallerSourceKind.InstalledFolder,
                        full,
                        "@inst.s2.detected_installed_title",
                        "@inst.s2.detected_installed_desc",
                        0));
                }
            }
            catch { }
        }

        void TryAddMediaZip(string candidate)
        {
            if (ct.IsCancellationRequested || results.Count >= 4) return;
            try
            {
                if (!File.Exists(candidate)) return;
                var full = Path.GetFullPath(candidate);
                if (!seen.Add(full)) return;
                using var archive = ZipFile.OpenRead(full);
                bool hasHdr = false, hasCab = false;
                foreach (var entry in archive.Entries)
                {
                    var name = Path.GetFileName(entry.FullName);
                    if (name.Equals("data1.hdr", StringComparison.OrdinalIgnoreCase)) hasHdr = true;
                    else if (name.Equals("data1.cab", StringComparison.OrdinalIgnoreCase)) hasCab = true;
                    if (hasHdr && hasCab) break;
                }
                if (hasHdr && hasCab)
                {
                    results.Add(new DetectedSourceItem(
                        InstallerSourceKind.MediaZip,
                        full,
                        "@inst.s2.detected_zip_title",
                        "@inst.s2.detected_zip_desc",
                        0));
                }
            }
            catch { }
        }

        // Check ancestors of current workspace, current working dir, and app dir (fast local read-only discovery).
        foreach (var seed in new[] { workspaceRoot, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            try
            {
                if (string.IsNullOrWhiteSpace(seed)) continue;
                var dir = new DirectoryInfo(Path.GetFullPath(seed));
                for (int depth = 0; depth < 6 && dir != null; depth++, dir = dir.Parent)
                {
                    TryAddMediaFolder(dir.FullName);
                    foreach (var zip in Directory.EnumerateFiles(dir.FullName, "*.zip"))
                        TryAddMediaZip(zip);
                }
            }
            catch { }
        }

        // Check standard installation paths (read-only).
        if (OperatingSystem.IsWindows())
        {
            TryAddInstalledFolder(@"C:\Program Files (x86)\MAXIS\The Sims");
            TryAddInstalledFolder(@"C:\Program Files\MAXIS\The Sims");
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (ct.IsCancellationRequested || results.Count >= 4) break;
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    var root = drive.RootDirectory.FullName;
                    TryAddInstalledFolder(Path.Combine(root, "Program Files (x86)", "MAXIS", "The Sims"));
                    TryAddInstalledFolder(Path.Combine(root, "Program Files", "MAXIS", "The Sims"));
                    TryAddInstalledFolder(Path.Combine(root, "MAXIS", "The Sims"));
                    TryAddInstalledFolder(Path.Combine(root, "Games", "The Sims"));
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(root))
                        {
                            if (ct.IsCancellationRequested || results.Count >= 4) break;
                            TryAddInstalledFolder(sub);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        else if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                TryAddInstalledFolder(Path.Combine(home, ".wine", "drive_c", "Program Files (x86)", "MAXIS", "The Sims"));
                TryAddInstalledFolder(Path.Combine(home, ".wine", "drive_c", "Program Files", "MAXIS", "The Sims"));
                TryAddInstalledFolder(Path.Combine(home, "Games", "The Sims"));
                TryAddInstalledFolder(Path.Combine(home, "The Sims"));
            }
        }

        // Prefer original media folder first, then .zip, then existing installation (D2).
        results.Sort((a, b) => ((int)a.Kind).CompareTo((int)b.Kind));
        return results;
    }

    public static InstallerSourceKind DetectSourceKindForPath(string path, InstallerSourceKind fallback)
    {
        if (string.IsNullOrWhiteSpace(path)) return fallback;
        var trimmed = path.Trim().Trim('"');
        if (File.Exists(trimmed) && trimmed.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return InstallerSourceKind.MediaZip;
        if (Directory.Exists(trimmed))
        {
            if (File.Exists(Path.Combine(trimmed, "Setup", "data1.hdr"))
                || File.Exists(Path.Combine(trimmed, "data1.hdr")))
                return InstallerSourceKind.MediaFolder;
            var gameDataDir = Path.Combine(trimmed, "GameData");
            if (Directory.Exists(gameDataDir)
                && Directory.EnumerateFiles(gameDataDir, "*.far", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true }).Any())
                return InstallerSourceKind.InstalledFolder;
        }
        return fallback;
    }

    public static long GetAvailableDiskBytes(string workspaceRoot)
    {
        try
        {
            var full = Path.GetFullPath(workspaceRoot);
            // Walk up to the nearest existing directory so Linux mount points (e.g. separate /home) report accurately.
            var probe = full;
            while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
                probe = Path.GetDirectoryName(probe);
            var target = !string.IsNullOrEmpty(probe) ? probe : (Path.GetPathRoot(full) ?? full);
            if (!string.IsNullOrEmpty(target))
            {
                var drive = new DriveInfo(target);
                if (drive.IsReady) return drive.AvailableFreeSpace;
            }
        }
        catch { }
        return -1;
    }

    public static long ComputeRequiredBytes(InstallerAnalysisResult analysis)
    {
        long selectedBytes = 0;
        bool anyExpansion = false;
        foreach (var comp in analysis.Components)
        {
            if (comp.Present && comp.Selected)
            {
                selectedBytes += comp.ExpandedBytes;
                if (comp.IsExpansion) anyExpansion = true;
            }
        }
        if (anyExpansion && analysis.SharedExpansionBytes > 0)
            selectedBytes += analysis.SharedExpansionBytes;
        return selectedBytes;
    }

    public static long ComputeDiskBudgetBytes(InstallerAnalysisResult analysis)
    {
        // Matches DataWorkspace.CheckAvailableDiskSpace: base snapshot + session copy + 64 MiB headroom.
        long selected = ComputeRequiredBytes(analysis);
        return checked(selected * 2L + 64L * 1024 * 1024);
    }

    public static InstallerAnalysisResult AnalyzeSource(
        string sourcePath,
        InstallerSourceKind preferredKind,
        string workspaceRoot,
        CancellationToken ct)
    {
        var cleanPath = sourcePath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleanPath))
            throw new InstallerUserException("@inst.s2.err_empty");
        if (!File.Exists(cleanPath) && !Directory.Exists(cleanPath))
            throw new InstallerUserException("@inst.s2.err_not_found");

        var kind = DetectSourceKindForPath(cleanPath, preferredKind);
        long availDisk = GetAvailableDiskBytes(workspaceRoot);

        if (kind == InstallerSourceKind.InstalledFolder)
        {
            try
            {
                var inv = Inventory.Inspect(cleanPath, ct);
                var comps = new List<InstallerComponentOption>
                {
                    new()
                    {
                        Id = "installed-all",
                        DisplayNameKey = "@inst.s4.comp.base",
                        DisplayName = ContentStrings.Tr("@inst.s4.comp.base"),
                        GroupNames = [],
                        ExpandedBytes = inv.TotalBytes,
                        Required = true,
                        Present = true,
                        Selected = true,
                        IsExpansion = false
                    }
                };
                return new InstallerAnalysisResult(
                    InstallerSourceKind.InstalledFolder,
                    Path.GetFullPath(cleanPath),
                    IsCompleteCollection: false,
                    DiscCount: 0,
                    PresentExpansionCount: 0,
                    HasMissingOptional: false,
                    SharedExpansionBytes: 0,
                    TotalSourceFiles: inv.Files.Length,
                    AvailableDiskBytes: availDisk,
                    Components: comps,
                    Cabinet: null);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                throw new InstallerUserException("@inst.s3.err_unrecognized");
            }
        }

        // Media folder or .zip cabinet inspection.
        try
        {
            using var provider = MediaVolumeProviders.Open(cleanPath);
            var cabinet = InstallShieldCabReader.Inspect(provider, ct);

            var bytesByGroup = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var presentGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int runtimeFileCount = 0;

            foreach (var entry in cabinet.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (!InstallShieldCabReader.TryResolveRuntimeTargetPath(entry, out _, out _, includeWebTemplates: false))
                    continue;
                runtimeFileCount++;
                presentGroups.Add(entry.GroupName);
                bytesByGroup[entry.GroupName] = bytesByGroup.GetValueOrDefault(entry.GroupName) + entry.ExpandedLength;
            }

            string[] essential = ["GameData_ALL_Recursive", "UIGraphics", "UserData", "TemplateUserData"];
            if (essential.Any(g => !presentGroups.Contains(g)))
                throw new InstallerUserException("@inst.s3.err_missing_base");

            var components = new List<InstallerComponentOption>();
            int presentExpansions = 0;
            bool missingOptional = false;
            foreach (var spec in MediaComponentSpecs)
            {
                bool present = spec.Groups.Any(g => presentGroups.Contains(g));
                long bytes = spec.Groups.Sum(g => bytesByGroup.GetValueOrDefault(g));
                if (!present && !spec.Required)
                {
                    missingOptional = true;
                    continue;
                }
                if (spec.IsExpansion && present) presentExpansions++;
                components.Add(new InstallerComponentOption
                {
                    Id = spec.Id,
                    DisplayNameKey = spec.NameKey,
                    DisplayName = spec.NameKey != null ? ContentStrings.Tr(spec.NameKey) : (spec.FixedName ?? spec.Id),
                    GroupNames = spec.Groups,
                    ExpandedBytes = bytes,
                    Required = spec.Required,
                    Present = present,
                    Selected = true,
                    IsExpansion = spec.IsExpansion
                });
            }

            long sharedBytes = bytesByGroup.GetValueOrDefault("ExpansionShared");
            bool isComplete = presentExpansions >= 8;

            return new InstallerAnalysisResult(
                kind,
                Path.GetFullPath(cleanPath),
                IsCompleteCollection: isComplete,
                DiscCount: cabinet.Volumes.Count,
                PresentExpansionCount: presentExpansions,
                HasMissingOptional: missingOptional,
                SharedExpansionBytes: sharedBytes,
                TotalSourceFiles: runtimeFileCount,
                AvailableDiskBytes: availDisk,
                Components: components,
                Cabinet: cabinet);
        }
        catch (InstallerUserException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (FileNotFoundException)
        {
            throw new InstallerUserException("@inst.s3.err_incomplete");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("truncad", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("Volume", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("cab", StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallerUserException("@inst.s3.err_incomplete");
        }
        catch
        {
            throw new InstallerUserException("@inst.s3.err_unrecognized");
        }
    }

    public static InstallerCompletedSummary ExecuteImport(
        string workspaceRoot,
        string assetDirectory,
        string languageTag,
        InstallerAnalysisResult analysis,
        object progressLock,
        InstallerProgressSnapshot progressState,
        CancellationToken ct)
    {
        var workspace = new DataWorkspace(workspaceRoot);
        long plannedBytes = ComputeRequiredBytes(analysis);
        int plannedFiles = Math.Max(1, analysis.TotalSourceFiles);

        lock (progressLock)
        {
            progressState.PhaseIndex = 0;
            progressState.BytesDone = 0;
            progressState.BytesTotal = Math.Max(1, plannedBytes);
            progressState.FilesDone = 0;
            progressState.FilesTotal = plannedFiles;
            progressState.Fraction = 0.01f;
            progressState.Cancelling = false;
        }

        if (analysis.Kind == InstallerSourceKind.InstalledFolder)
        {
            var instCopyPaths = new Dictionary<string, long>(StringComparer.Ordinal);
            long instCopyBytes = 0;
            bool instCopyStarted = false;
            var inst = workspace.Import(analysis.SourcePath, ct, p =>
            {
                lock (progressLock)
                {
                    if (p.Phase == "copy" && !string.IsNullOrEmpty(p.RelativePath))
                    {
                        instCopyStarted = true;
                        long prev = instCopyPaths.GetValueOrDefault(p.RelativePath);
                        if (p.Bytes > prev) { instCopyBytes += p.Bytes - prev; instCopyPaths[p.RelativePath] = p.Bytes; }
                        progressState.PhaseIndex = 0;
                        progressState.FilesDone = Math.Min(plannedFiles, instCopyPaths.Count);
                        progressState.BytesDone = Math.Min(plannedBytes, instCopyBytes);
                        float cFrac = Math.Clamp(instCopyBytes / (float)Math.Max(1, plannedBytes), 0f, 1f);
                        progressState.Fraction = Math.Max(progressState.Fraction, Math.Clamp(0.15f + 0.45f * cFrac, 0.15f, 0.60f));
                    }
                    else if (!instCopyStarted)
                    {
                        progressState.PhaseIndex = 0;
                        progressState.Fraction = Math.Min(0.15f, Math.Max(progressState.Fraction, 0.02f) + 0.00005f);
                    }
                    else
                    {
                        progressState.PhaseIndex = 1;
                        progressState.Fraction = Math.Min(0.72f, Math.Max(progressState.Fraction, 0.62f) + 0.0001f);
                    }
                }
            });

            int totalInstFiles = Math.Max(1, inst.Files.Length);
            long totalInstBytes = Math.Max(1, inst.Files.Sum(f => f.Length));
            lock (progressLock)
            {
                progressState.PhaseIndex = 1;
                progressState.FilesDone = totalInstFiles;
                progressState.FilesTotal = totalInstFiles;
                progressState.BytesDone = totalInstBytes;
                progressState.BytesTotal = totalInstBytes;
                progressState.Fraction = Math.Max(progressState.Fraction, 0.72f);
            }

            var profile = workspace.CreateProfile(inst.Id, ct);
            var sessPaths = new Dictionary<string, long>(StringComparer.Ordinal);
            long sessBytes = 0;
            var session = workspace.CreateLegacySession(inst.Id, profile.Id, ct, p =>
            {
                lock (progressLock)
                {
                    progressState.PhaseIndex = 2;
                    progressState.FilesDone = totalInstFiles;
                    progressState.BytesDone = totalInstBytes;
                    if (p.Phase == "copy" && !string.IsNullOrEmpty(p.RelativePath))
                    {
                        long prev = sessPaths.GetValueOrDefault(p.RelativePath);
                        if (p.Bytes > prev) { sessBytes += p.Bytes - prev; sessPaths[p.RelativePath] = p.Bytes; }
                        float sFrac = Math.Clamp(sessBytes / (float)totalInstBytes, 0f, 1f);
                        progressState.Fraction = Math.Max(progressState.Fraction, Math.Clamp(0.75f + 0.17f * sFrac, 0.75f, 0.92f));
                    }
                    else if (p.Phase == "verify-session")
                    {
                        progressState.Fraction = Math.Max(progressState.Fraction, 0.92f);
                    }
                }
            }, deleteStagingOnFailure: true);

            lock (progressLock)
            {
                progressState.PhaseIndex = 3;
                progressState.FilesDone = totalInstFiles;
                progressState.BytesDone = totalInstBytes;
                progressState.Fraction = Math.Max(progressState.Fraction, 0.96f);
            }

            var preflight = Ts1ContentPreflight.Check(session.BasePath, session.UserPath, assetDirectory);
            if (!preflight.Ok)
                throw new InvalidDataException("Preflight failed.");
            workspace.WriteFrontendSessionPointer(session);

            lock (progressLock)
            {
                progressState.PhaseIndex = 3;
                progressState.Fraction = 1f;
            }

            return new InstallerCompletedSummary(
                session.Id,
                inst.Files.Length,
                inst.Files.Sum(f => f.Length),
                inst.ExcludedFiles.Length,
                languageTag,
                []);
        }

        // Media folder or .zip import.
        var selectedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool anyExp = false;
        foreach (var comp in analysis.Components)
        {
            if (comp.Present && comp.Selected)
            {
                foreach (var g in comp.GroupNames) selectedGroups.Add(g);
                if (comp.IsExpansion) anyExp = true;
            }
        }
        if (anyExp) selectedGroups.Add("ExpansionShared");

        // Recompute exact planned file count for selected groups when cabinet info is available.
        if (analysis.Cabinet != null)
        {
            int count = 0;
            foreach (var entry in analysis.Cabinet.Files)
            {
                if (InstallShieldCabReader.TryResolveRuntimeTargetPath(entry, out _, out _, includeWebTemplates: false)
                    && selectedGroups.Contains(entry.GroupName))
                    count++;
            }
            if (count > 0)
            {
                plannedFiles = count;
                lock (progressLock) progressState.FilesTotal = plannedFiles;
            }
        }

        int extractedFiles = 0;
        var verifyPaths = new Dictionary<string, long>(StringComparer.Ordinal);
        long verifyBytesTotal = 0;
        var profileHashPaths = new HashSet<string>(StringComparer.Ordinal);
        var sessionOpenPaths = new HashSet<string>(StringComparer.Ordinal);
        var sessionCopyPaths = new Dictionary<string, long>(StringComparer.Ordinal);
        long sessionCopyBytesTotal = 0;
        var sessionVerifyPaths = new Dictionary<string, long>(StringComparer.Ordinal);
        long sessionVerifyBytesTotal = 0;
        int stageMode = 0; // 0=extract, 1=verify-install, 2=create-profile, 3=create-session-copy, 4=verify-session, 5=preflight/finalize
        var mediaResult = workspace.ImportMedia(
            analysis.SourcePath,
            new MediaImportOptions(
                SelectedGroups: selectedGroups,
                IncludeWebTemplates: false,
                KeepStagingOnFailure: false,
                CreateSessionAndPointer: true,
                AssetDirectory: assetDirectory),
            ct,
            p =>
            {
                lock (progressLock)
                {
                    switch (p.Phase)
                    {
                        case "extract-media":
                            stageMode = 0;
                            extractedFiles++;
                            progressState.PhaseIndex = 0;
                            progressState.FilesDone = Math.Min(plannedFiles, extractedFiles);
                            progressState.BytesDone = Math.Min(plannedBytes, p.Bytes);
                            float fracExtract = progressState.BytesDone / (float)Math.Max(1, plannedBytes);
                            progressState.Fraction = Math.Clamp(0.02f + 0.56f * fracExtract, 0.02f, 0.58f);
                            break;
                        case "verify-install":
                            stageMode = 1;
                            verifyPaths.Clear();
                            verifyBytesTotal = 0;
                            progressState.PhaseIndex = 1;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.58f);
                            break;
                        case "create-profile":
                            stageMode = 2;
                            profileHashPaths.Clear();
                            progressState.PhaseIndex = 1;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.68f);
                            break;
                        case "create-session":
                            stageMode = 3;
                            sessionOpenPaths.Clear();
                            sessionCopyPaths.Clear();
                            sessionCopyBytesTotal = 0;
                            progressState.PhaseIndex = 2;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.72f);
                            break;
                        case "verify-session":
                            stageMode = 4;
                            sessionVerifyPaths.Clear();
                            sessionVerifyBytesTotal = 0;
                            progressState.PhaseIndex = 2;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.89f);
                            break;
                        case "hash":
                            if (!string.IsNullOrEmpty(p.RelativePath))
                            {
                                progressState.FilesDone = plannedFiles;
                                progressState.BytesDone = plannedBytes;
                                if (stageMode == 1)
                                {
                                    long prev = verifyPaths.GetValueOrDefault(p.RelativePath);
                                    if (p.Bytes > prev) { verifyBytesTotal += p.Bytes - prev; verifyPaths[p.RelativePath] = p.Bytes; }
                                    progressState.PhaseIndex = 1;
                                    float vFrac = Math.Clamp(verifyBytesTotal / (float)Math.Max(1, plannedBytes), 0f, 1f);
                                    progressState.Fraction = Math.Clamp(0.58f + 0.10f * vFrac, progressState.Fraction, 0.68f);
                                }
                                else if (stageMode == 2)
                                {
                                    profileHashPaths.Add(p.RelativePath);
                                    float pFrac = Math.Clamp(profileHashPaths.Count / (float)Math.Max(1, plannedFiles), 0f, 1f);
                                    progressState.PhaseIndex = 1;
                                    progressState.Fraction = Math.Clamp(0.68f + 0.04f * pFrac, progressState.Fraction, 0.72f);
                                }
                                else if (stageMode == 3)
                                {
                                    sessionOpenPaths.Add(p.RelativePath);
                                    float oFrac = Math.Clamp(sessionOpenPaths.Count / (float)Math.Max(1, plannedFiles), 0f, 1f);
                                    progressState.PhaseIndex = 2;
                                    progressState.Fraction = Math.Clamp(0.72f + 0.05f * oFrac, progressState.Fraction, 0.77f);
                                }
                                else if (stageMode == 4)
                                {
                                    long prev = sessionVerifyPaths.GetValueOrDefault(p.RelativePath);
                                    if (p.Bytes > prev) { sessionVerifyBytesTotal += p.Bytes - prev; sessionVerifyPaths[p.RelativePath] = p.Bytes; }
                                    progressState.PhaseIndex = 2;
                                    float svFrac = Math.Clamp(sessionVerifyBytesTotal / (float)Math.Max(1, plannedBytes), 0f, 1f);
                                    progressState.Fraction = Math.Clamp(0.89f + 0.07f * svFrac, progressState.Fraction, 0.96f);
                                }
                            }
                            break;
                        case "copy":
                            if (!string.IsNullOrEmpty(p.RelativePath))
                            {
                                progressState.FilesDone = plannedFiles;
                                progressState.BytesDone = plannedBytes;
                                if (stageMode == 3)
                                {
                                    long prev = sessionCopyPaths.GetValueOrDefault(p.RelativePath);
                                    if (p.Bytes > prev) { sessionCopyBytesTotal += p.Bytes - prev; sessionCopyPaths[p.RelativePath] = p.Bytes; }
                                    progressState.PhaseIndex = 2;
                                    float cFrac = Math.Clamp(sessionCopyBytesTotal / (float)Math.Max(1, plannedBytes), 0f, 1f);
                                    progressState.Fraction = Math.Clamp(0.77f + 0.12f * cFrac, progressState.Fraction, 0.89f);
                                }
                            }
                            break;
                        case "preflight":
                            stageMode = 5;
                            progressState.PhaseIndex = 3;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.97f);
                            break;
                        case "finalize":
                            stageMode = 5;
                            progressState.PhaseIndex = 3;
                            progressState.FilesDone = plannedFiles;
                            progressState.BytesDone = plannedBytes;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.99f);
                            break;
                        default:
                            if (progressState.PhaseIndex < 1) progressState.PhaseIndex = 1;
                            progressState.Fraction = Math.Max(progressState.Fraction, 0.60f);
                            break;
                    }
                }
            });

        if (mediaResult.Session == null || mediaResult.Preflight == null || !mediaResult.Preflight.Ok)
            throw new InvalidDataException("Session setup did not complete.");

        lock (progressLock)
        {
            progressState.PhaseIndex = 3;
            progressState.FilesDone = mediaResult.Media.ImportedFileCount;
            progressState.FilesTotal = mediaResult.Media.ImportedFileCount;
            progressState.BytesDone = mediaResult.Media.ImportedBytes;
            progressState.BytesTotal = Math.Max(1, mediaResult.Media.ImportedBytes);
            progressState.Fraction = 1f;
        }

        var sk = mediaResult.Media.Skipped;
        int totalSkipped = sk.ExcludedGroups + sk.WebTemplates + sk.ExcludedExtensions + sk.External + sk.Invalid + sk.UnselectedOptional;

        return new InstallerCompletedSummary(
            mediaResult.Session.Id,
            mediaResult.Media.ImportedFileCount,
            mediaResult.Media.ImportedBytes,
            totalSkipped,
            languageTag,
            mediaResult.Media.Warnings);
    }
}

internal sealed class InstallerUserException(string messageKey) : Exception(messageKey)
{
    public string MessageKey { get; } = messageKey;
}
