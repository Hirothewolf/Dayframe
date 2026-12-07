using System.Globalization;
using System.IO.Compression;
using Android.Content;
using Android.OS;
using Android.Provider;
using Microsoft.Win32.SafeHandles;
using RuntimeLab.Storage;

namespace RuntimeLab.AndroidHost;

internal enum SafSourceKind
{
    Unknown = 0,
    InstalledFolder = 1,
    MediaFolder = 2,
    InstalledZip = 3,
    MediaZip = 4
}

internal sealed record SafDetectedPack(string Id, string DisplayName, bool IsExpansion);

internal sealed record SafCheckItem(bool Ok, string Key, string? DetailArg = null);

internal sealed record SafFileEntry(string DocumentId, string CanonicalRelativePath, long SizeBytes, bool IsNeighborhood);

internal sealed record SafInspectionResult(
    bool IsValid,
    SafSourceKind Kind,
    Android.Net.Uri SourceUri,
    string SourceLabel,
    IReadOnlyList<SafDetectedPack> DetectedPacks,
    IReadOnlyList<SafCheckItem> Checks,
    long EstimatedBytes,
    long RequiredWithMarginBytes,
    long AvailableBytes,
    bool HasEnoughSpace,
    bool ExistingSavesPreserved,
    string? ZipRootPrefix,
    IReadOnlyList<SafFileEntry>? PlannedFolderFiles,
    string? CabRootDocId,
    Dictionary<int, (string DocId, long Size)>? CabVolumeDocs,
    string? CabHeaderDocId,
    long CabHeaderSize,
    string? ZipCabHeaderEntry,
    Dictionary<int, string>? ZipCabVolumeEntries,
    string? FatalErrorKey);

internal sealed record SafImportProgress(string PhaseKey, float Fraction, long BytesDone, long BytesTotal);

/// <summary>
/// Fast, atomic Android SAF importer for Dayframe first-boot setup:
/// - Uses direct ContentResolver.Query + DocumentsContract.BuildChildDocumentsUriUsingTree (1 cursor per directory,
///   avoiding slow per-file DocumentFile.ListFiles IPCs).
/// - Supports installed TS1 folders, original InstallShield media folders (data1.hdr/data*.cab), and .zip archives.
/// - Normalizes canonical TS1 file/directory casing for Android's case-sensitive filesystem.
/// - Stages into base.importing/ (and user.importing/ only if no saves exist) and promotes atomically on 100% completion,
///   deleting temporary staging on Cancel/Error while strictly preserving existing user/ saves.
/// </summary>
internal static class AndroidSafImporter
{
    private const long SafetyMarginBytes = 150L * 1024 * 1024; // 150 MiB headroom
    private const int CopyBufferSize = 256 * 1024;
    private const string DirectoryMime = DocumentsContract.Document.MimeTypeDir;

    private static readonly string[] ChildProjection =
    [
        DocumentsContract.Document.ColumnDocumentId,
        DocumentsContract.Document.ColumnDisplayName,
        DocumentsContract.Document.ColumnMimeType,
        DocumentsContract.Document.ColumnSize
    ];

    private static readonly HashSet<string> SkippedRootDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "# Crack", "Crack", "Support", "DirectX", "Setup", "WebPages", ".git", "__MACOSX"
    };

    private static readonly HashSet<string> SkippedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".msi", ".msp", ".bat", ".cmd", ".com", ".scr", ".ocx", ".sys",
        ".lnk", ".url", ".cab", ".hdr", ".log", ".tmp", ".bak", ".dmp", ".pdb", ".ds_store"
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "desktop.ini", ".DS_Store", "autorun.inf"
    };

    // Canonical top-level TS1 folder casing for Android's case-sensitive filesystem.
    private static readonly Dictionary<string, string> CanonicalTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GameData"] = "GameData",
        ["ExpansionPack"] = "ExpansionPack",
        ["ExpansionPack2"] = "ExpansionPack2",
        ["ExpansionPack3"] = "ExpansionPack3",
        ["ExpansionPack4"] = "ExpansionPack4",
        ["ExpansionPack5"] = "ExpansionPack5",
        ["ExpansionPack6"] = "ExpansionPack6",
        ["ExpansionPack7"] = "ExpansionPack7",
        ["ExpansionPackGOLD"] = "ExpansionPackGOLD",
        ["ExpansionShared"] = "ExpansionShared",
        ["Music"] = "Music",
        ["SoundData"] = "SoundData",
        ["UIGraphics"] = "UIGraphics",
        ["Downloads"] = "Downloads",
        ["TemplateUserData"] = "TemplateUserData",
        ["TemplateDowntown"] = "TemplateDowntown",
        ["TemplateVacation"] = "TemplateVacation",
        ["TemplateCommunity"] = "TemplateCommunity",
        ["TemplateStudiotown"] = "TemplateStudiotown",
        ["TemplateMagictown"] = "TemplateMagictown",
        ["TemplateFamilyUnleashed"] = "TemplateFamilyUnleashed",
        ["TemplateNPCs"] = "TemplateNPCs",
        ["UserData"] = "UserData",
        ["UserData2"] = "UserData2",
        ["UserData3"] = "UserData3",
        ["UserData4"] = "UserData4",
        ["UserData5"] = "UserData5",
        ["UserData6"] = "UserData6",
        ["UserData7"] = "UserData7",
        ["UserData8"] = "UserData8",
    };

    // Exact paths opened directly by FreeSO/Simitone (Ts1ContentPreflight.RequiredBaseFiles & RequiredNeighborhoodFiles).
    private static readonly Dictionary<string, string> CanonicalRelativePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GameData/Global/Global.far"] = "GameData/Global/Global.far",
        ["GameData/floors.iff"] = "GameData/floors.iff",
        ["GameData/walls.iff"] = "GameData/walls.iff",
        ["GameData/Build.iff"] = "GameData/Build.iff",
        ["GameData/Objects/Objects.far"] = "GameData/Objects/Objects.far",
    };

    private static readonly Dictionary<string, string> CanonicalGameDataSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Global"] = "Global",
        ["Objects"] = "Objects",
        ["Roofs"] = "Roofs",
        ["Floors"] = "Floors",
        ["Walls"] = "Walls",
        ["Skins"] = "Skins",
        ["Textures"] = "Textures",
        ["Textures2"] = "Textures2",
        ["Animation"] = "Animation",
        ["UserObjects"] = "UserObjects",
    };

    private static readonly Dictionary<string, string> CanonicalNeighborhoodFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Neighborhood.iff"] = "Neighborhood.iff",
        ["LotLocations.iff"] = "LotLocations.iff",
        ["LotZoning.iff"] = "LotZoning.iff",
        ["StreetNames.iff"] = "StreetNames.iff",
        ["Houses/NeighborhoodDesc.iff"] = "Houses/NeighborhoodDesc.iff",
        ["Houses/STDesc.iff"] = "Houses/STDesc.iff",
    };

    private static readonly (string Folder, string Id, string Name)[] ExpansionFolderSpecs =
    [
        ("ExpansionPack",     "ep1",    "Livin' Large"),
        ("ExpansionPack2",    "ep2",    "House Party"),
        ("ExpansionPack3",    "ep3",    "Hot Date"),
        ("ExpansionPack4",    "ep4",    "Vacation"),
        ("ExpansionPack5",    "ep5",    "Unleashed"),
        ("ExpansionPack6",    "ep6",    "Superstar"),
        ("ExpansionPack7",    "ep7",    "Makin' Magic"),
        ("ExpansionPackGOLD", "deluxe", "Deluxe"),
    ];

    private static readonly (string Group, string Id, string Name)[] ExpansionCabGroupSpecs =
    [
        ("ExpansionPack1",    "ep1",    "Livin' Large"),
        ("ExpansionPack2",    "ep2",    "House Party"),
        ("ExpansionPack3",    "ep3",    "Hot Date"),
        ("ExpansionPack4",    "ep4",    "Vacation"),
        ("ExpansionPack5",    "ep5",    "Unleashed"),
        ("ExpansionPack6",    "ep6",    "Superstar"),
        ("ExpansionPack7",    "ep7",    "Makin' Magic"),
        ("ExpansionPackGOLD", "deluxe", "Deluxe"),
    ];

    private sealed record SafNode(string DocumentId, string Name, bool IsDirectory, long Size);

    public static bool HasExistingUserSaves(string workspaceDir)
    {
        var userData = Path.Combine(workspaceDir, "user", "data");
        if (!Directory.Exists(userData)) return false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(userData))
            {
                var name = Path.GetFileName(dir);
                if (name != null && Inventory.IsNeighborhoodDirectory(name)
                    && File.Exists(Path.Combine(dir, "Neighborhood.iff")))
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public static long GetAvailableSpaceBytes(string workspaceDir)
    {
        try
        {
            var probe = Path.GetFullPath(workspaceDir);
            while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
                probe = Path.GetDirectoryName(probe);
            if (!string.IsNullOrEmpty(probe))
            {
                using var stat = new StatFs(probe);
                return stat.AvailableBytes;
            }
        }
        catch { }
        return -1;
    }

    public static void CleanupStaleStaging(string workspaceDir)
    {
        SafeDeleteDir(Path.Combine(workspaceDir, "base.importing"));
        SafeDeleteDir(Path.Combine(workspaceDir, "user.importing"));
        SafeDeleteDir(Path.Combine(workspaceDir, "base.old"));
    }

    // =========================================================================
    // 1. Inspect SAF Folder (ACTION_OPEN_DOCUMENT_TREE) — direct cursor queries
    // =========================================================================
    public static SafInspectionResult InspectFolderUri(
        Context context,
        Android.Net.Uri treeUri,
        string workspaceDir,
        CancellationToken ct)
    {
        var resolver = context.ContentResolver ?? throw new InvalidOperationException("ContentResolver unavailable.");
        var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri)
            ?? throw new InvalidDataException("Invalid SAF tree URI.");
        var label = FormatTreeLabel(treeUri, rootDocId);
        bool existingSaves = HasExistingUserSaves(workspaceDir);
        long availBytes = GetAvailableSpaceBytes(workspaceDir);

        var topChildren = QueryChildren(resolver, treeUri, rootDocId, ct);

        // Auto-unwrap a single wrapper subfolder (e.g., user picked parent folder containing "The Sims/").
        if (!LooksLikeTs1Root(topChildren))
        {
            var subDirs = topChildren.Where(c => c.IsDirectory && !SkippedRootDirs.Contains(c.Name)).ToList();
            if (subDirs.Count == 1)
            {
                var inner = QueryChildren(resolver, treeUri, subDirs[0].DocumentId, ct);
                if (LooksLikeTs1Root(inner))
                {
                    rootDocId = subDirs[0].DocumentId;
                    label = label + " / " + subDirs[0].Name;
                    topChildren = inner;
                }
            }
        }

        // Case A: Original InstallShield media folder (data1.hdr + data1.cab at root or Setup/).
        if (TryFindCabInSafTree(resolver, treeUri, rootDocId, topChildren, ct,
                out var cabDirDocId, out var hdrDoc, out var cabVolumes))
        {
            return InspectCabSafFolder(resolver, treeUri, label, existingSaves, availBytes, cabDirDocId!, hdrDoc!, cabVolumes!, ct);
        }

        // Case B: Installed TS1 folder.
        var planned = new List<SafFileEntry>(4096);
        var presentTopDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foundRequiredBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool hasUserDataNeighborhood = false;
        bool hasTemplateUserData = false;
        long totalBytes = 0;

        foreach (var child in topChildren)
        {
            ct.ThrowIfCancellationRequested();
            if (!child.IsDirectory) continue;
            if (SkippedRootDirs.Contains(child.Name)) continue;
            if (!CanonicalTopDirs.TryGetValue(child.Name, out var canonTop)) continue;

            presentTopDirs.Add(canonTop);
            bool isNeighborhood = Inventory.IsNeighborhoodDirectory(canonTop);
            if (canonTop.Equals("TemplateUserData", StringComparison.OrdinalIgnoreCase))
                hasTemplateUserData = true;

            // Skip reading UserData* files into plan if existing user saves are already preserved.
            if (isNeighborhood && existingSaves)
                continue;

            var queue = new Queue<(string DocId, string RelPrefix)>();
            queue.Enqueue((child.DocumentId, canonTop));

            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dirDocId, relPrefix) = queue.Dequeue();
                var nodes = QueryChildren(resolver, treeUri, dirDocId, ct);
                foreach (var n in nodes)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(n.Name) || n.Name == "." || n.Name == "..") continue;
                    if (n.IsDirectory)
                    {
                        if (n.Name.Equals("Web Pages", StringComparison.OrdinalIgnoreCase)) continue;
                        var seg = NormalizeSegment(relPrefix, n.Name);
                        queue.Enqueue((n.DocumentId, relPrefix + "/" + seg));
                    }
                    else
                    {
                        if (ShouldSkipFile(n.Name)) continue;
                        var canonRel = CanonicalizeRelativePath(relPrefix + "/" + n.Name);
                        long sz = Math.Max(0, n.Size);
                        planned.Add(new SafFileEntry(n.DocumentId, canonRel, sz, isNeighborhood));
                        totalBytes += sz;

                        if (CanonicalRelativePaths.ContainsKey(canonRel))
                            foundRequiredBase[canonRel] = n.DocumentId;
                        if (canonRel.Equals("UserData/Neighborhood.iff", StringComparison.OrdinalIgnoreCase))
                            hasUserDataNeighborhood = true;
                    }
                }
            }
        }

        // Validate magic headers on Global.far & floors.iff when present.
        bool baseFilesPresent = Ts1ContentPreflight.RequiredBaseFiles.All(f => foundRequiredBase.ContainsKey(f));
        bool baseHeadersValid = baseFilesPresent
            && VerifySafMagic(resolver, treeUri, foundRequiredBase["GameData/Global/Global.far"], "FAR!byAZ"u8)
            && VerifySafMagic(resolver, treeUri, foundRequiredBase["GameData/Objects/Objects.far"], "FAR!byAZ"u8)
            && VerifySafMagic(resolver, treeUri, foundRequiredBase["GameData/floors.iff"], "IFF FILE 2."u8);

        bool neighborhoodOk = existingSaves || hasUserDataNeighborhood || hasTemplateUserData;

        var packs = new List<SafDetectedPack>();
        if (baseHeadersValid)
            packs.Add(new SafDetectedPack("base", "@pack.base", false));
        foreach (var (folder, id, name) in ExpansionFolderSpecs)
        {
            if (presentTopDirs.Contains(folder))
                packs.Add(new SafDetectedPack(id, name, true));
        }

        long reqWithMargin = totalBytes + SafetyMarginBytes;
        bool spaceOk = availBytes < 0 || availBytes >= reqWithMargin;

        var checks = new List<SafCheckItem>
        {
            new(baseHeadersValid, baseHeadersValid ? "check_base_ok" : "check_base_missing"),
            new(neighborhoodOk, neighborhoodOk ? "check_neigh_ok" : "check_neigh_missing"),
            new(spaceOk, spaceOk ? "check_space_ok" : "check_space_low")
        };

        bool valid = baseHeadersValid && neighborhoodOk;
        return new SafInspectionResult(
            IsValid: valid,
            Kind: SafSourceKind.InstalledFolder,
            SourceUri: treeUri,
            SourceLabel: label,
            DetectedPacks: packs,
            Checks: checks,
            EstimatedBytes: totalBytes,
            RequiredWithMarginBytes: reqWithMargin,
            AvailableBytes: availBytes,
            HasEnoughSpace: spaceOk,
            ExistingSavesPreserved: existingSaves,
            ZipRootPrefix: null,
            PlannedFolderFiles: planned,
            CabRootDocId: null,
            CabVolumeDocs: null,
            CabHeaderDocId: null,
            CabHeaderSize: 0,
            ZipCabHeaderEntry: null,
            ZipCabVolumeEntries: null,
            FatalErrorKey: null);
    }

    private static SafInspectionResult InspectCabSafFolder(
        ContentResolver resolver,
        Android.Net.Uri treeUri,
        string label,
        bool existingSaves,
        long availBytes,
        string cabDirDocId,
        SafNode hdrDoc,
        Dictionary<int, (string DocId, long Size)> cabVolumes,
        CancellationToken ct)
    {
        using var provider = new SafDirectoryMediaVolumeProvider(resolver, treeUri, hdrDoc.DocumentId, cabVolumes);
        var info = InstallShieldCabReader.Inspect(provider, ct);
        return BuildCabInspectionResult(
            SafSourceKind.MediaFolder, treeUri, label, info, existingSaves, availBytes,
            extraTempBytes: 0,
            cabRootDocId: cabDirDocId, cabVolumes: cabVolumes, cabHeaderDocId: hdrDoc.DocumentId, cabHeaderSize: hdrDoc.Size,
            zipCabHeader: null, zipCabVolumes: null);
    }

    // =========================================================================
    // 2. Inspect SAF .zip (ACTION_OPEN_DOCUMENT)
    // =========================================================================
    public static SafInspectionResult InspectZipUri(
        Context context,
        Android.Net.Uri zipUri,
        string workspaceDir,
        CancellationToken ct)
    {
        var resolver = context.ContentResolver ?? throw new InvalidOperationException("ContentResolver unavailable.");
        var label = QuerySingleDisplayName(resolver, zipUri) ?? "archive.zip";
        bool existingSaves = HasExistingUserSaves(workspaceDir);
        long availBytes = GetAvailableSpaceBytes(workspaceDir);

        using var fs = OpenSeekableStream(resolver, zipUri);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);

        // Check if this ZIP contains InstallShield media (data1.hdr + data1.cab).
        string? hdrEntryName = null;
        var cabEntries = new Dictionary<int, string>();
        long maxCabEntryBytes = 0;

        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = GetZipEntryFileName(e.FullName);
            if (string.IsNullOrEmpty(name)) continue;
            if (name.Equals("data1.hdr", StringComparison.OrdinalIgnoreCase) && hdrEntryName == null)
                hdrEntryName = e.FullName;
            else if (TryParseCabVolumeNumber(name, out int vol))
            {
                cabEntries.TryAdd(vol, e.FullName);
                if (e.Length > maxCabEntryBytes) maxCabEntryBytes = e.Length;
            }
        }

        if (hdrEntryName != null && cabEntries.ContainsKey(1))
        {
            using var provider = new ZipArchiveMediaVolumeProvider(archive, hdrEntryName, cabEntries, tempDir: null);
            var info = InstallShieldCabReader.Inspect(provider, ct);
            return BuildCabInspectionResult(
                SafSourceKind.MediaZip, zipUri, label, info, existingSaves, availBytes,
                extraTempBytes: maxCabEntryBytes,
                cabRootDocId: null, cabVolumes: null, cabHeaderDocId: null, cabHeaderSize: 0,
                zipCabHeader: hdrEntryName, zipCabVolumes: cabEntries);
        }

        // Otherwise inspect as an installed TS1 folder inside a .zip.
        string rootPrefix = DetectZipRootPrefix(archive);
        var presentTopDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requiredBaseEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        bool hasUserDataNeighborhood = false;
        bool hasTemplateUserData = false;
        long totalBytes = 0;

        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(GetZipEntryFileName(e.FullName))) continue;
            if (!TryNormalizeZipEntryPath(e.FullName, rootPrefix, out var canonRel, out var topDir, out bool isNeighborhood))
                continue;

            presentTopDirs.Add(topDir);
            if (topDir.Equals("TemplateUserData", StringComparison.OrdinalIgnoreCase))
                hasTemplateUserData = true;
            if (isNeighborhood && existingSaves)
                continue;

            totalBytes += Math.Max(0, e.Length);
            if (CanonicalRelativePaths.ContainsKey(canonRel))
                requiredBaseEntries[canonRel] = e;
            if (canonRel.Equals("UserData/Neighborhood.iff", StringComparison.OrdinalIgnoreCase))
                hasUserDataNeighborhood = true;
        }

        bool baseFilesPresent = Ts1ContentPreflight.RequiredBaseFiles.All(f => requiredBaseEntries.ContainsKey(f));
        bool baseHeadersValid = baseFilesPresent
            && VerifyZipMagic(requiredBaseEntries["GameData/Global/Global.far"], "FAR!byAZ"u8)
            && VerifyZipMagic(requiredBaseEntries["GameData/Objects/Objects.far"], "FAR!byAZ"u8)
            && VerifyZipMagic(requiredBaseEntries["GameData/floors.iff"], "IFF FILE 2."u8);

        bool neighborhoodOk = existingSaves || hasUserDataNeighborhood || hasTemplateUserData;

        var packs = new List<SafDetectedPack>();
        if (baseHeadersValid)
            packs.Add(new SafDetectedPack("base", "@pack.base", false));
        foreach (var (folder, id, name) in ExpansionFolderSpecs)
        {
            if (presentTopDirs.Contains(folder))
                packs.Add(new SafDetectedPack(id, name, true));
        }

        long reqWithMargin = totalBytes + SafetyMarginBytes;
        bool spaceOk = availBytes < 0 || availBytes >= reqWithMargin;

        var checks = new List<SafCheckItem>
        {
            new(baseHeadersValid, baseHeadersValid ? "check_base_ok" : "check_base_missing"),
            new(neighborhoodOk, neighborhoodOk ? "check_neigh_ok" : "check_neigh_missing"),
            new(spaceOk, spaceOk ? "check_space_ok" : "check_space_low")
        };

        return new SafInspectionResult(
            IsValid: baseHeadersValid && neighborhoodOk,
            Kind: SafSourceKind.InstalledZip,
            SourceUri: zipUri,
            SourceLabel: label,
            DetectedPacks: packs,
            Checks: checks,
            EstimatedBytes: totalBytes,
            RequiredWithMarginBytes: reqWithMargin,
            AvailableBytes: availBytes,
            HasEnoughSpace: spaceOk,
            ExistingSavesPreserved: existingSaves,
            ZipRootPrefix: rootPrefix,
            PlannedFolderFiles: null,
            CabRootDocId: null,
            CabVolumeDocs: null,
            CabHeaderDocId: null,
            CabHeaderSize: 0,
            ZipCabHeaderEntry: null,
            ZipCabVolumeEntries: null,
            FatalErrorKey: null);
    }

    private static SafInspectionResult BuildCabInspectionResult(
        SafSourceKind kind,
        Android.Net.Uri uri,
        string label,
        InstallShieldCabinetInfo info,
        bool existingSaves,
        long availBytes,
        long extraTempBytes,
        string? cabRootDocId,
        Dictionary<int, (string DocId, long Size)>? cabVolumes,
        string? cabHeaderDocId,
        long cabHeaderSize,
        string? zipCabHeader,
        Dictionary<int, string>? zipCabVolumes)
    {
        var presentGroups = new HashSet<string>(info.Groups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        bool hasGlobalFar = false;
        bool hasObjectsFar = false;

        foreach (var entry in info.Files)
        {
            if (!InstallShieldCabReader.TryResolveRuntimeTargetPath(entry, out var targetRel, out _, includeWebTemplates: false))
                continue;
            var canon = CanonicalizeRelativePath(targetRel);
            if (existingSaves && canon.StartsWith("UserData", StringComparison.OrdinalIgnoreCase))
                continue;
            expandedBytes += Math.Max(0, entry.ExpandedLength);
            if (canon.Equals("GameData/Global/Global.far", StringComparison.OrdinalIgnoreCase)) hasGlobalFar = true;
            if (canon.Equals("GameData/Objects/Objects.far", StringComparison.OrdinalIgnoreCase)) hasObjectsFar = true;
        }

        bool baseOk = hasGlobalFar && hasObjectsFar;
        var packs = new List<SafDetectedPack>();
        if (baseOk)
            packs.Add(new SafDetectedPack("base", "@pack.base", false));
        foreach (var (group, id, name) in ExpansionCabGroupSpecs)
        {
            if (presentGroups.Contains(group))
                packs.Add(new SafDetectedPack(id, name, true));
        }

        long reqWithMargin = expandedBytes + extraTempBytes + SafetyMarginBytes;
        bool spaceOk = availBytes < 0 || availBytes >= reqWithMargin;

        var checks = new List<SafCheckItem>
        {
            new(baseOk, baseOk ? "check_base_ok" : "check_base_missing"),
            new(true, "check_neigh_ok"),
            new(spaceOk, spaceOk ? "check_space_ok" : "check_space_low")
        };

        return new SafInspectionResult(
            IsValid: baseOk,
            Kind: kind,
            SourceUri: uri,
            SourceLabel: label,
            DetectedPacks: packs,
            Checks: checks,
            EstimatedBytes: expandedBytes,
            RequiredWithMarginBytes: reqWithMargin,
            AvailableBytes: availBytes,
            HasEnoughSpace: spaceOk,
            ExistingSavesPreserved: existingSaves,
            ZipRootPrefix: null,
            PlannedFolderFiles: null,
            CabRootDocId: cabRootDocId,
            CabVolumeDocs: cabVolumes,
            CabHeaderDocId: cabHeaderDocId,
            CabHeaderSize: cabHeaderSize,
            ZipCabHeaderEntry: zipCabHeader,
            ZipCabVolumeEntries: zipCabVolumes,
            FatalErrorKey: null);
    }

    // =========================================================================
    // 3. Atomic Import (base.importing -> base, preserving existing user/)
    // =========================================================================
    public static void ExecuteImport(
        Context context,
        SafInspectionResult inspection,
        string workspaceDir,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        if (!inspection.IsValid)
            throw new InvalidDataException("Source validation did not pass.");

        long availNow = GetAvailableSpaceBytes(workspaceDir);
        if (availNow >= 0 && availNow < inspection.RequiredWithMarginBytes)
            throw new IOException("INSUFFICIENT_SPACE");

        CleanupStaleStaging(workspaceDir);

        var baseStagingRoot = Path.Combine(workspaceDir, "base.importing");
        var baseStagingData = Path.Combine(baseStagingRoot, "data");
        var userStagingRoot = Path.Combine(workspaceDir, "user.importing");
        var userStagingData = Path.Combine(userStagingRoot, "data");
        var finalBaseRoot = Path.Combine(workspaceDir, "base");
        var finalBaseOld = Path.Combine(workspaceDir, "base.old");
        var finalUserRoot = Path.Combine(workspaceDir, "user");
        var finalUserData = Path.Combine(finalUserRoot, "data");

        bool preserveExistingSaves = HasExistingUserSaves(workspaceDir);
        Directory.CreateDirectory(baseStagingData);
        if (!preserveExistingSaves)
            Directory.CreateDirectory(userStagingData);

        var resolver = context.ContentResolver ?? throw new InvalidOperationException("ContentResolver unavailable.");

        try
        {
            long totalBytes = Math.Max(1L, inspection.EstimatedBytes);
            onProgress(new SafImportProgress("phase_copying", 0.01f, 0, totalBytes));

            switch (inspection.Kind)
            {
                case SafSourceKind.InstalledFolder:
                    ImportInstalledSafFolder(resolver, inspection, baseStagingData, preserveExistingSaves ? null : userStagingData, totalBytes, onProgress, ct);
                    break;
                case SafSourceKind.InstalledZip:
                    ImportInstalledZip(resolver, inspection, baseStagingData, preserveExistingSaves ? null : userStagingData, totalBytes, onProgress, ct);
                    break;
                case SafSourceKind.MediaFolder:
                    ImportCabSafFolder(resolver, inspection, baseStagingData, preserveExistingSaves ? null : userStagingData, totalBytes, onProgress, ct);
                    break;
                case SafSourceKind.MediaZip:
                    ImportCabZip(resolver, inspection, baseStagingRoot, baseStagingData, preserveExistingSaves ? null : userStagingData, totalBytes, onProgress, ct);
                    break;
                default:
                    throw new InvalidDataException("Unsupported source kind.");
            }

            ct.ThrowIfCancellationRequested();

            // Phase 2: Hydrate neighborhoods (ONLY in staged user.importing if fresh install; NEVER touch existing saves!).
            onProgress(new SafImportProgress("phase_neighborhoods", 0.90f, totalBytes, totalBytes));
            string targetUserDataForCheck;
            if (!preserveExistingSaves)
            {
                // If source had TemplateUserData without UserData, seed UserData from TemplateUserData first.
                EnsureUserData1Seeded(baseStagingData, userStagingData, ct);
                DataWorkspace.HydrateNeighborhoods(baseStagingData, userStagingData, ct);
                targetUserDataForCheck = userStagingData;
            }
            else
            {
                targetUserDataForCheck = finalUserData;
            }

            // Phase 3: Strict case-sensitive preflight BEFORE atomic promotion!
            ct.ThrowIfCancellationRequested();
            onProgress(new SafImportProgress("phase_verifying", 0.95f, totalBytes, totalBytes));
            var preflight = Ts1ContentPreflight.Check(baseStagingData, targetUserDataForCheck, workspaceDir, caseSensitive: true);
            if (!preflight.Ok)
                throw new InvalidDataException("Preflight failed: " + preflight.Summary());

            // Atomic promotion: swap base.importing -> base, and (only if fresh install) user.importing -> user.
            if (Directory.Exists(finalBaseRoot))
                Directory.Move(finalBaseRoot, finalBaseOld);
            Directory.Move(baseStagingRoot, finalBaseRoot);
            SafeDeleteDir(finalBaseOld);

            if (!preserveExistingSaves)
            {
                if (Directory.Exists(finalUserRoot))
                    SafeDeleteDir(finalUserRoot);
                Directory.Move(userStagingRoot, finalUserRoot);
            }

            onProgress(new SafImportProgress("phase_done", 1.0f, totalBytes, totalBytes));
        }
        catch
        {
            // Clean rollback: remove incomplete staging, restore base if swap was interrupted, NEVER touch user saves!
            SafeDeleteDir(baseStagingRoot);
            SafeDeleteDir(userStagingRoot);
            if (!Directory.Exists(finalBaseRoot) && Directory.Exists(finalBaseOld))
            {
                try { Directory.Move(finalBaseOld, finalBaseRoot); } catch { }
            }
            throw;
        }
    }

    private static void ImportInstalledSafFolder(
        ContentResolver resolver,
        SafInspectionResult inspection,
        string baseStagingData,
        string? userStagingData,
        long totalBytes,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        var files = inspection.PlannedFolderFiles ?? [];
        var buf = new byte[CopyBufferSize];
        long copiedBytes = 0;
        long lastReportTick = 0;

        foreach (var item in files)
        {
            ct.ThrowIfCancellationRequested();
            string destRoot = item.IsNeighborhood ? (userStagingData ?? "") : baseStagingData;
            if (string.IsNullOrEmpty(destRoot)) continue;

            string destPath = SafeCombineUnderRoot(destRoot, item.CanonicalRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            var docUri = DocumentsContract.BuildDocumentUriUsingTree(inspection.SourceUri, item.DocumentId)!;
            using var input = resolver.OpenInputStream(docUri)
                ?? throw new IOException($"Unable to open SAF document: {item.CanonicalRelativePath}");
            using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize);

            int read;
            while ((read = input.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buf, 0, read);
                copiedBytes += read;
                long now = System.Environment.TickCount64;
                if (now - lastReportTick >= 120)
                {
                    lastReportTick = now;
                    float frac = Math.Clamp(0.02f + 0.86f * (copiedBytes / (float)totalBytes), 0.02f, 0.88f);
                    onProgress(new SafImportProgress("phase_copying", frac, Math.Min(copiedBytes, totalBytes), totalBytes));
                }
            }
        }
    }

    private static void ImportInstalledZip(
        ContentResolver resolver,
        SafInspectionResult inspection,
        string baseStagingData,
        string? userStagingData,
        long totalBytes,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        using var fs = OpenSeekableStream(resolver, inspection.SourceUri);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);

        var buf = new byte[CopyBufferSize];
        long copiedBytes = 0;
        long lastReportTick = 0;
        string prefix = inspection.ZipRootPrefix ?? "";

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(GetZipEntryFileName(entry.FullName))) continue;
            if (!TryNormalizeZipEntryPath(entry.FullName, prefix, out var canonRel, out _, out bool isNeighborhood))
                continue;

            string destRoot = isNeighborhood ? (userStagingData ?? "") : baseStagingData;
            if (string.IsNullOrEmpty(destRoot)) continue;

            string destPath = SafeCombineUnderRoot(destRoot, canonRel);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            using var input = entry.Open();
            using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize);
            int read;
            while ((read = input.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buf, 0, read);
                copiedBytes += read;
                long now = System.Environment.TickCount64;
                if (now - lastReportTick >= 120)
                {
                    lastReportTick = now;
                    float frac = Math.Clamp(0.02f + 0.86f * (copiedBytes / (float)totalBytes), 0.02f, 0.88f);
                    onProgress(new SafImportProgress("phase_copying", frac, Math.Min(copiedBytes, totalBytes), totalBytes));
                }
            }
        }
    }

    private static void ImportCabSafFolder(
        ContentResolver resolver,
        SafInspectionResult inspection,
        string baseStagingData,
        string? userStagingData,
        long totalBytes,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        using var provider = new SafDirectoryMediaVolumeProvider(
            resolver, inspection.SourceUri, inspection.CabHeaderDocId!, inspection.CabVolumeDocs!);
        ExtractCabProvider(provider, baseStagingData, userStagingData, totalBytes, onProgress, ct);
    }

    private static void ImportCabZip(
        ContentResolver resolver,
        SafInspectionResult inspection,
        string baseStagingRoot,
        string baseStagingData,
        string? userStagingData,
        long totalBytes,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        var cabTempDir = Path.Combine(baseStagingRoot, "_cab_tmp");
        Directory.CreateDirectory(cabTempDir);
        try
        {
            using var fs = OpenSeekableStream(resolver, inspection.SourceUri);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
            using var provider = new ZipArchiveMediaVolumeProvider(
                archive, inspection.ZipCabHeaderEntry!, inspection.ZipCabVolumeEntries!, cabTempDir);
            ExtractCabProvider(provider, baseStagingData, userStagingData, totalBytes, onProgress, ct);
        }
        finally
        {
            SafeDeleteDir(cabTempDir);
        }
    }

    private static void ExtractCabProvider(
        IMediaVolumeProvider provider,
        string baseStagingData,
        string? userStagingData,
        long totalBytes,
        Action<SafImportProgress> onProgress,
        CancellationToken ct)
    {
        var info = InstallShieldCabReader.Inspect(provider, ct);
        long extractedBytes = 0;
        long lastReportTick = 0;

        foreach (var entry in info.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (!InstallShieldCabReader.TryResolveRuntimeTargetPath(entry, out var targetRel, out _, includeWebTemplates: false))
                continue;

            var canonRel = CanonicalizeRelativePath(targetRel);
            var topSeg = canonRel.Split('/')[0];
            bool isNeighborhood = Inventory.IsNeighborhoodDirectory(topSeg);
            string destRoot = isNeighborhood ? (userStagingData ?? "") : baseStagingData;
            if (string.IsNullOrEmpty(destRoot)) continue;

            string destPath = SafeCombineUnderRoot(destRoot, canonRel);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            using (var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize))
            {
                InstallShieldCabReader.StreamEntry(provider, info, entry, output, computeSha256: false, cancellation: ct);
            }

            extractedBytes += Math.Max(0, entry.ExpandedLength);
            long now = System.Environment.TickCount64;
            if (now - lastReportTick >= 120)
            {
                lastReportTick = now;
                float frac = Math.Clamp(0.02f + 0.86f * (extractedBytes / (float)totalBytes), 0.02f, 0.88f);
                onProgress(new SafImportProgress("phase_copying", frac, Math.Min(extractedBytes, totalBytes), totalBytes));
            }
        }
    }

    // =========================================================================
    // Helper routines (fast SAF cursor, magic verification, casing, safety)
    // =========================================================================
    private static List<SafNode> QueryChildren(ContentResolver resolver, Android.Net.Uri treeUri, string parentDocId, CancellationToken ct)
    {
        var list = new List<SafNode>();
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocId);
        if (childrenUri == null) return list;

        using var cursor = resolver.Query(childrenUri, ChildProjection, null, null, null);
        if (cursor == null) return list;

        int idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        int nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        int mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);
        int sizeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnSize);

        while (cursor.MoveToNext())
        {
            ct.ThrowIfCancellationRequested();
            var docId = idCol >= 0 ? cursor.GetString(idCol) : null;
            var name = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            var mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            long size = (sizeCol >= 0 && !cursor.IsNull(sizeCol)) ? cursor.GetLong(sizeCol) : 0L;
            if (string.IsNullOrEmpty(docId) || string.IsNullOrEmpty(name)) continue;
            list.Add(new SafNode(docId, name, string.Equals(mime, DirectoryMime, StringComparison.Ordinal), size));
        }
        return list;
    }

    private static bool LooksLikeTs1Root(List<SafNode> nodes)
    {
        foreach (var n in nodes)
        {
            if (n.IsDirectory && (n.Name.Equals("GameData", StringComparison.OrdinalIgnoreCase)
                || n.Name.Equals("Setup", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!n.IsDirectory && n.Name.Equals("data1.hdr", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool TryFindCabInSafTree(
        ContentResolver resolver,
        Android.Net.Uri treeUri,
        string rootDocId,
        List<SafNode> topChildren,
        CancellationToken ct,
        out string? cabDirDocId,
        out SafNode? hdrDoc,
        out Dictionary<int, (string DocId, long Size)>? volumes)
    {
        cabDirDocId = null;
        hdrDoc = null;
        volumes = null;

        bool ExtractFrom(string dirId, List<SafNode> items, out SafNode? foundHdr, out Dictionary<int, (string DocId, long Size)> foundVols)
        {
            foundHdr = items.FirstOrDefault(n => !n.IsDirectory && n.Name.Equals("data1.hdr", StringComparison.OrdinalIgnoreCase));
            foundVols = new Dictionary<int, (string, long)>();
            if (foundHdr == null) return false;
            foreach (var n in items)
            {
                if (!n.IsDirectory && TryParseCabVolumeNumber(n.Name, out int vol))
                    foundVols[vol] = (n.DocumentId, Math.Max(0, n.Size));
            }
            return foundVols.ContainsKey(1);
        }

        if (ExtractFrom(rootDocId, topChildren, out hdrDoc, out volumes))
        {
            cabDirDocId = rootDocId;
            return true;
        }

        var setupNode = topChildren.FirstOrDefault(n => n.IsDirectory && n.Name.Equals("Setup", StringComparison.OrdinalIgnoreCase));
        if (setupNode != null)
        {
            var setupChildren = QueryChildren(resolver, treeUri, setupNode.DocumentId, ct);
            if (ExtractFrom(setupNode.DocumentId, setupChildren, out hdrDoc, out volumes))
            {
                cabDirDocId = setupNode.DocumentId;
                return true;
            }
        }

        return false;
    }

    private static bool VerifySafMagic(ContentResolver resolver, Android.Net.Uri treeUri, string docId, ReadOnlySpan<byte> expected)
    {
        try
        {
            var docUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
            if (docUri == null) return false;
            using var stream = resolver.OpenInputStream(docUri);
            if (stream == null) return false;
            Span<byte> buf = stackalloc byte[16];
            int total = 0;
            while (total < expected.Length)
            {
                int r = stream.Read(buf[total..]);
                if (r <= 0) break;
                total += r;
            }
            return total >= expected.Length && buf[..expected.Length].SequenceEqual(expected);
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyZipMagic(ZipArchiveEntry entry, ReadOnlySpan<byte> expected)
    {
        try
        {
            using var stream = entry.Open();
            Span<byte> buf = stackalloc byte[16];
            int total = 0;
            while (total < expected.Length)
            {
                int r = stream.Read(buf[total..]);
                if (r <= 0) break;
                total += r;
            }
            return total >= expected.Length && buf[..expected.Length].SequenceEqual(expected);
        }
        catch
        {
            return false;
        }
    }

    private static string GetZipEntryFileName(string fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return "";
        var clean = fullName.Replace('\\', '/');
        if (clean.EndsWith('/')) return "";
        int slash = clean.LastIndexOf('/');
        return slash >= 0 ? clean[(slash + 1)..] : clean;
    }

    private static string DetectZipRootPrefix(ZipArchive archive)
    {
        // 1. Direct sentinel match: works with 0, 1, 2 or N wrapper folders and ignores top-level READMEs.
        string? bestPrefix = null;
        foreach (var e in archive.Entries)
        {
            var clean = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(clean) || clean.EndsWith('/')) continue;
            if (clean.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (var marker in new[] { "GameData/Global/Global.far", "GameData/Objects/Objects.far", "GameData/floors.iff" })
            {
                if (clean.Equals(marker, StringComparison.OrdinalIgnoreCase))
                    return "";
                var slashMarker = "/" + marker;
                int idx = clean.IndexOf(slashMarker, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    var candidate = clean[..(idx + 1)];
                    if (bestPrefix == null || candidate.Length < bestPrefix.Length)
                        bestPrefix = candidate;
                }
            }
        }
        if (bestPrefix != null)
            return bestPrefix;

        // 2. Fallback: single common wrapper folder.
        var topFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasDirectKnownTop = false;

        foreach (var e in archive.Entries)
        {
            var clean = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(clean)) continue;
            var slash = clean.IndexOf('/');
            if (slash <= 0) continue;
            var first = clean[..slash];
            if (first.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
            if (CanonicalTopDirs.ContainsKey(first))
            {
                hasDirectKnownTop = true;
                break;
            }
            topFolders.Add(first);
            if (topFolders.Count > 2) break;
        }

        if (!hasDirectKnownTop && topFolders.Count == 1)
            return topFolders.First() + "/";
        return "";
    }

    private static bool TryNormalizeZipEntryPath(
        string fullName,
        string rootPrefix,
        out string canonicalRel,
        out string canonicalTopDir,
        out bool isNeighborhood)
    {
        canonicalRel = "";
        canonicalTopDir = "";
        isNeighborhood = false;

        var clean = fullName.Replace('\\', '/').TrimStart('/');
        if (!string.IsNullOrEmpty(rootPrefix) && clean.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            clean = clean[rootPrefix.Length..];

        var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        if (parts.Any(p => p == "." || p == "..")) return false;
        if (SkippedRootDirs.Contains(parts[0])) return false;
        if (!CanonicalTopDirs.TryGetValue(parts[0], out canonicalTopDir!)) return false;
        if (parts.Any(p => p.Equals("Web Pages", StringComparison.OrdinalIgnoreCase))) return false;
        if (ShouldSkipFile(parts[^1])) return false;

        parts[0] = canonicalTopDir;
        if (canonicalTopDir == "GameData" && parts.Length >= 3 && CanonicalGameDataSubdirs.TryGetValue(parts[1], out var canonSub))
            parts[1] = canonSub;

        canonicalRel = CanonicalizeRelativePath(string.Join('/', parts));
        isNeighborhood = Inventory.IsNeighborhoodDirectory(canonicalTopDir);
        return true;
    }

    private static string NormalizeSegment(string parentRelPrefix, string segment)
    {
        if (parentRelPrefix.Equals("GameData", StringComparison.OrdinalIgnoreCase)
            && CanonicalGameDataSubdirs.TryGetValue(segment, out var canonSub))
            return canonSub;
        if (Inventory.IsNeighborhoodDirectory(parentRelPrefix)
            && segment.Equals("Houses", StringComparison.OrdinalIgnoreCase))
            return "Houses";
        if (Inventory.IsNeighborhoodDirectory(parentRelPrefix)
            && segment.Equals("Patch", StringComparison.OrdinalIgnoreCase))
            return "Patch";
        return segment;
    }

    private static string CanonicalizeRelativePath(string rel)
    {
        var clean = rel.Replace('\\', '/').TrimStart('/');
        if (CanonicalRelativePaths.TryGetValue(clean, out var exact))
            return exact;

        var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return clean;
        if (CanonicalTopDirs.TryGetValue(parts[0], out var top))
            parts[0] = top;

        if (parts[0] == "GameData" && parts.Length >= 3 && CanonicalGameDataSubdirs.TryGetValue(parts[1], out var sub))
            parts[1] = sub;

        if (Inventory.IsNeighborhoodDirectory(parts[0]) && parts.Length >= 2)
        {
            var tail = string.Join('/', parts[1..]);
            if (CanonicalNeighborhoodFiles.TryGetValue(tail, out var exactTail))
                return parts[0] + "/" + exactTail;
            if (parts.Length >= 3 && parts[1].Equals("Houses", StringComparison.OrdinalIgnoreCase))
                parts[1] = "Houses";
            if (parts.Length >= 3 && parts[1].Equals("Patch", StringComparison.OrdinalIgnoreCase))
                parts[1] = "Patch";
        }

        var joined = string.Join('/', parts);
        return CanonicalRelativePaths.TryGetValue(joined, out var finalExact) ? finalExact : joined;
    }

    private static bool ShouldSkipFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        if (SkippedFileNames.Contains(fileName)) return true;
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && SkippedExtensions.Contains(ext);
    }

    private static string SafeCombineUnderRoot(string rootDir, string relativePath)
    {
        var rootFull = Path.GetFullPath(rootDir);
        var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == "." || p == ".." || p.IndexOfAny([':', '\\', '\0']) >= 0))
            throw new InvalidDataException($"Unsafe relative path rejected: {relativePath}");
        var combined = Path.GetFullPath(Path.Combine([rootFull, .. parts]));
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Path escaped staging root: {relativePath}");
        return combined;
    }

    private static void EnsureUserData1Seeded(string baseDataDir, string userDataDir, CancellationToken ct)
    {
        var ud1 = Path.Combine(userDataDir, "UserData");
        if (File.Exists(Path.Combine(ud1, "Neighborhood.iff")))
            return;

        var tpl = Path.Combine(baseDataDir, "TemplateUserData");
        if (!Directory.Exists(tpl)) return;
        CopyDirRecursive(tpl, ud1, ct);
    }

    private static void CopyDirRecursive(string srcDir, string dstDir, CancellationToken ct)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(srcDir))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            var target = Path.Combine(dstDir, name);
            if (Directory.Exists(entry))
                CopyDirRecursive(entry, target, ct);
            else if (!File.Exists(target))
                File.Copy(entry, target, overwrite: false);
        }
    }

    private static bool TryParseCabVolumeNumber(string name, out int number)
    {
        number = 0;
        if (name.Length <= 8
            || !name.StartsWith("data", StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            return false;
        var digits = name[4..^4];
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return false;
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= 1;
    }

    private static FileStream OpenSeekableStream(ContentResolver resolver, Android.Net.Uri uri)
    {
        using var pfd = resolver.OpenFileDescriptor(uri, "r")
            ?? throw new IOException("Unable to open selected file descriptor.");
        int rawFd = pfd.DetachFd();
        if (rawFd < 0)
            throw new IOException("Unable to detach native file descriptor from SAF provider.");

        var handle = new SafeFileHandle((nint)rawFd, ownsHandle: true);
        FileStream? fs = null;
        try
        {
            fs = new FileStream(handle, FileAccess.Read, 65536, isAsync: false);
            if (!fs.CanSeek)
                throw new IOException("Selected archive provider does not support seekable file access.");
            // Verify actual lseek/fstat support on the underlying fd (catches non-seekable pipes).
            _ = fs.Length;
            fs.Seek(0, SeekOrigin.Begin);
            return fs;
        }
        catch
        {
            if (fs != null) fs.Dispose();
            else handle.Dispose();
            throw;
        }
    }

    private static string FormatTreeLabel(Android.Net.Uri treeUri, string rootDocId)
    {
        var decoded = rootDocId;
        int colon = decoded.IndexOf(':');
        if (colon >= 0 && colon + 1 < decoded.Length)
            decoded = decoded[(colon + 1)..];
        decoded = decoded.Trim('/');
        if (string.IsNullOrWhiteSpace(decoded))
            return treeUri.LastPathSegment ?? "Folder";
        return decoded.Replace("/", " / ");
    }

    private static string? QuerySingleDisplayName(ContentResolver resolver, Android.Net.Uri uri)
    {
        try
        {
            using var c = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (c != null && c.MoveToFirst())
            {
                var name = c.GetString(0);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
        }
        catch { }
        return uri.LastPathSegment;
    }

    private static void SafeDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    // =========================================================================
    // IMediaVolumeProvider adapters for Android SAF (folder & .zip)
    // =========================================================================
    private sealed class SafDirectoryMediaVolumeProvider : IMediaVolumeProvider
    {
        private readonly ContentResolver resolver;
        private readonly Android.Net.Uri treeUri;
        private readonly string headerDocId;
        private readonly Dictionary<int, (string DocId, long Size)> volumes;

        public SafDirectoryMediaVolumeProvider(
            ContentResolver resolver,
            Android.Net.Uri treeUri,
            string headerDocId,
            Dictionary<int, (string DocId, long Size)> volumes)
        {
            this.resolver = resolver;
            this.treeUri = treeUri;
            this.headerDocId = headerDocId;
            this.volumes = volumes;
        }

        public string SourceDescription => treeUri.ToString() ?? "SAF media";
        public string SourceKind => "saf-media-folder";

        public Stream OpenHeader()
        {
            var uri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, headerDocId)!;
            using var src = resolver.OpenInputStream(uri) ?? throw new IOException("Unable to open data1.hdr.");
            var ms = new MemoryStream();
            src.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }

        public bool VolumeExists(int volumeNumber) => volumes.ContainsKey(volumeNumber);

        public long GetVolumeLength(int volumeNumber)
        {
            if (!volumes.TryGetValue(volumeNumber, out var v))
                throw new FileNotFoundException($"Missing volume data{volumeNumber}.cab.");
            if (v.Size > 0) return v.Size;
            var uri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, v.DocId)!;
            using var pfd = resolver.OpenFileDescriptor(uri, "r");
            return pfd?.StatSize ?? 0;
        }

        public Stream OpenVolume(int volumeNumber)
        {
            if (!volumes.TryGetValue(volumeNumber, out var v))
                throw new FileNotFoundException($"Missing volume data{volumeNumber}.cab.");
            var uri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, v.DocId)!;
            return OpenSeekableStream(resolver, uri);
        }

        public MediaSourceFingerprint CaptureFingerprint() => new(SourceKind, []);

        public void Dispose() { }
    }

    private sealed class ZipArchiveMediaVolumeProvider : IMediaVolumeProvider
    {
        private readonly ZipArchive archive;
        private readonly string headerEntryName;
        private readonly Dictionary<int, string> volumeEntryNames;
        private readonly string? tempDir;
        private readonly Dictionary<int, string> cachedFiles = [];

        public ZipArchiveMediaVolumeProvider(
            ZipArchive archive,
            string headerEntryName,
            Dictionary<int, string> volumeEntryNames,
            string? tempDir)
        {
            this.archive = archive;
            this.headerEntryName = headerEntryName;
            this.volumeEntryNames = volumeEntryNames;
            this.tempDir = tempDir;
        }

        public string SourceDescription => "SAF media .zip";
        public string SourceKind => "saf-media-zip";

        public Stream OpenHeader()
        {
            var entry = archive.GetEntry(headerEntryName) ?? throw new FileNotFoundException("data1.hdr missing in .zip.");
            var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }

        public bool VolumeExists(int volumeNumber) => volumeEntryNames.ContainsKey(volumeNumber);

        public long GetVolumeLength(int volumeNumber)
        {
            if (!volumeEntryNames.TryGetValue(volumeNumber, out var name))
                throw new FileNotFoundException($"Missing data{volumeNumber}.cab in .zip.");
            return archive.GetEntry(name)?.Length ?? 0;
        }

        public Stream OpenVolume(int volumeNumber)
        {
            if (!volumeEntryNames.TryGetValue(volumeNumber, out var name))
                throw new FileNotFoundException($"Missing data{volumeNumber}.cab in .zip.");
            var entry = archive.GetEntry(name) ?? throw new FileNotFoundException(name);

            // Inspection mode (tempDir == null): InstallShieldCabReader.Inspect only reads the
            // 0x54-byte volume header at offset 0. Read only the first 512 bytes in memory (0 disk I/O).
            if (string.IsNullOrEmpty(tempDir))
            {
                var headerBuf = new byte[512];
                int total = 0;
                using (var src = entry.Open())
                {
                    while (total < headerBuf.Length)
                    {
                        int r = src.Read(headerBuf, total, headerBuf.Length - total);
                        if (r <= 0) break;
                        total += r;
                    }
                }
                return new MemoryStream(headerBuf, 0, total, writable: false);
            }

            if (!cachedFiles.TryGetValue(volumeNumber, out var path) || !File.Exists(path))
            {
                // Keep only one unpacked CAB volume at a time to minimize storage footprint on phones.
                foreach (var old in cachedFiles.Values)
                {
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                }
                cachedFiles.Clear();

                path = Path.Combine(tempDir, $"data{volumeNumber}.cab");
                using (var src = entry.Open())
                using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize))
                {
                    src.CopyTo(dst);
                }
                cachedFiles[volumeNumber] = path;
            }

            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize);
        }

        public MediaSourceFingerprint CaptureFingerprint() => new(SourceKind, []);

        public void Dispose()
        {
            foreach (var old in cachedFiles.Values)
            {
                try { if (File.Exists(old)) File.Delete(old); } catch { }
            }
            cachedFiles.Clear();
        }
    }
}
