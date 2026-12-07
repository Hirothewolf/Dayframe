using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RuntimeLab.Storage;

public sealed record MediaImportOptions(
    IReadOnlySet<string>? SelectedGroups = null,
    bool IncludeWebTemplates = false,
    bool KeepStagingOnFailure = false,
    bool CreateSessionAndPointer = true,
    string? AssetDirectory = null);

public sealed record MediaImportSkippedSummary(
    int ExcludedGroups,
    int WebTemplates,
    int ExcludedExtensions,
    int External,
    int Invalid,
    int UnselectedOptional);

public sealed record MediaImportMetadata(
    int SchemaVersion,
    string SourceKind,
    string SourceDescription,
    string HeaderSha256,
    string CabinetVersionHex,
    string EditionLabel,
    string[] ImportedGroups,
    string[] PresentExpansions,
    string[] MissingOptionalGroups,
    string[] Warnings,
    int ImportedFileCount,
    long ImportedBytes,
    MediaImportSkippedSummary Skipped,
    string ToolVersion,
    DateTime ImportedUtc);

public sealed record MediaImportResult(
    SnapshotManifest Installation,
    MediaImportMetadata Media,
    SnapshotManifest? Profile,
    LegacySession? Session,
    Ts1ContentPreflightResult? Preflight,
    string? FrontendSessionPointerPath);

public sealed partial class DataWorkspace
{
    private static readonly string[] EssentialBaseGroups =
    [
        "GameData_ALL_Recursive",
        "UIGraphics",
        "UserData",
        "TemplateUserData"
    ];

    private static readonly (string GroupName, string Label)[] KnownExpansions =
    [
        ("ExpansionPack1", "Livin' Large (EP1)"),
        ("ExpansionPack2", "House Party (EP2)"),
        ("ExpansionPack3", "Hot Date (EP3)"),
        ("ExpansionPack4", "Vacation (EP4)"),
        ("ExpansionPack5", "Unleashed (EP5)"),
        ("ExpansionPack6", "Superstar (EP6)"),
        ("ExpansionPack7", "Makin' Magic (EP7)"),
        ("ExpansionPackGOLD", "Deluxe")
    ];

    public MediaImportResult ImportMedia(
        string sourcePath,
        MediaImportOptions? options = null,
        CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        options ??= new MediaImportOptions();

        var resolvedSource = LocalPaths.Root(sourcePath);
        var sourceDirForDisjoint = File.Exists(resolvedSource)
            ? Path.GetDirectoryName(resolvedSource) ?? resolvedSource
            : resolvedSource;
        LocalPaths.Disjoint(sourceDirForDisjoint, root);

        using var provider = MediaVolumeProviders.Open(resolvedSource);
        return ImportMedia(provider, options, cancellation, progress);
    }

    public MediaImportResult ImportMedia(
        IMediaVolumeProvider provider,
        MediaImportOptions? options = null,
        CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        options ??= new MediaImportOptions();
        cancellation.ThrowIfCancellationRequested();

        var initialFingerprint = provider.CaptureFingerprint();
        var cabinet = InstallShieldCabReader.Inspect(provider, cancellation);
        var headerSha256 = ComputeHeaderSha256(provider);

        var presentGroupNames = new HashSet<string>(
            cabinet.Groups.Where(g => g.FileCount > 0).Select(g => g.Name),
            StringComparer.OrdinalIgnoreCase);

        // Spec §13 item 5: reject only if essential base game groups are missing.
        var missingBase = EssentialBaseGroups
            .Where(g => !presentGroupNames.Contains(g))
            .ToArray();
        if (missingBase.Length > 0)
        {
            throw new InvalidDataException(
                $"Jogo base incompleto na midia (grupos obrigatorios ausentes: {string.Join(", ", missingBase)}).");
        }

        // Spec §13 item 5: missing optional expansions -> import what exists and warn.
        var warnings = new List<string>();
        var missingOptional = new List<string>();
        foreach (var kv in InstallShieldCabReader.RuntimeGroups.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (kv.Value.Required) continue;
            if (!presentGroupNames.Contains(kv.Key))
            {
                missingOptional.Add(kv.Key);
            }
        }
        if (missingOptional.Count > 0)
        {
            warnings.Add($"Grupos opcionais ausentes na midia (importando apenas o que existe): {string.Join(", ", missingOptional)}.");
        }

        HashSet<string>? selectedSet = null;
        if (options.SelectedGroups != null && options.SelectedGroups.Count > 0)
        {
            selectedSet = new HashSet<string>(options.SelectedGroups, StringComparer.OrdinalIgnoreCase);
            foreach (var req in InstallShieldCabReader.RuntimeGroups.Values.Where(v => v.Required))
            {
                if (presentGroupNames.Contains(req.GroupName))
                    selectedSet.Add(req.GroupName);
            }
            bool anyExpansionSelected = selectedSet.Any(g =>
                InstallShieldCabReader.TryGetRuntimeGroup(g, out var m)
                && m != null
                && (m.Category.StartsWith("Expansion", StringComparison.OrdinalIgnoreCase)
                    || m.Category.Equals("Deluxe", StringComparison.OrdinalIgnoreCase)));
            if (anyExpansionSelected && presentGroupNames.Contains("ExpansionShared"))
                selectedSet.Add("ExpansionShared");
        }

        // Plan runtime extraction, validating normalized paths and rejecting collisions before any disk write.
        var planned = new List<(InstallShieldFileEntry Entry, string TargetPath)>();
        var pathKeys = new HashSet<string>(StringComparer.Ordinal);
        var dirKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var excludedFiles = new List<string>();
        var importedGroups = new HashSet<string>(StringComparer.Ordinal);

        int skipExcludedGroup = 0;
        int skipWebTemplates = 0;
        int skipExcludedExt = 0;
        int skipExternal = 0;
        int skipInvalid = 0;
        int skipUnselected = 0;
        long plannedBytes = 0;

        foreach (var entry in cabinet.Files)
        {
            cancellation.ThrowIfCancellationRequested();

            if (!InstallShieldCabReader.TryResolveRuntimeTargetPath(
                entry,
                out var targetPath,
                out var skipReason,
                options.IncludeWebTemplates))
            {
                switch (skipReason)
                {
                    case "invalid": skipInvalid++; break;
                    case "external": skipExternal++; break;
                    case "excluded-group": skipExcludedGroup++; break;
                    case "web-template": skipWebTemplates++; break;
                    case "excluded-extension":
                        skipExcludedExt++;
                        excludedFiles.Add($"{entry.GroupName}/{entry.GroupRelativePath.Replace('\\', '/').TrimStart('/')}");
                        break;
                }
                continue;
            }

            if (selectedSet != null && !selectedSet.Contains(entry.GroupName))
            {
                skipUnselected++;
                continue;
            }

            var key = ContentPath.Key(targetPath);
            if (!pathKeys.Add(key))
                throw new InvalidDataException($"Colisao de caminho (maiusculas/Unicode ou duplicado) na midia: {targetPath}");

            // Register all parent directories and detect case collisions between parent directory spellings.
            var parts = targetPath.Split('/');
            for (int i = 1; i < parts.Length; i++)
            {
                var dir = string.Join('/', parts.Take(i));
                var dKey = ContentPath.Key(dir);
                if (dirKeys.TryGetValue(dKey, out var existingDir) && existingDir != dir)
                    throw new InvalidDataException($"Colisao de diretorio na midia: '{existingDir}' vs '{dir}'.");
                dirKeys[dKey] = dir;
            }

            importedGroups.Add(entry.GroupName);
            planned.Add((entry, targetPath));
            checked { plannedBytes += entry.ExpandedLength; }
        }

        foreach (var (_, targetPath) in planned)
        {
            if (dirKeys.ContainsKey(ContentPath.Key(targetPath)))
                throw new InvalidDataException($"Colisao arquivo/diretorio na midia: {targetPath}");
        }

        if (planned.Count == 0)
            throw new InvalidDataException("Nenhum arquivo de runtime selecionado para importacao.");

        CheckAvailableDiskSpace(root, plannedBytes, options.CreateSessionAndPointer);

        var orderedDirs = dirKeys.Values.Order(StringComparer.Ordinal).ToArray();
        var id = Guid.NewGuid().ToString("N");
        var stage = BeginStage(id);
        var stageData = LocalPaths.Resolve(stage, "data");

        SnapshotManifest installationManifest;
        MediaImportMetadata metadata;

        try
        {
            foreach (var dir in orderedDirs)
            {
                cancellation.ThrowIfCancellationRequested();
                Directory.CreateDirectory(LocalPaths.Resolve(stageData, dir));
            }

            var extracted = InstallShieldCabReader.ExtractEntries(
                provider,
                cabinet,
                planned,
                stageData,
                cancellation,
                progress);

            var finalFingerprint = provider.CaptureFingerprint();
            if (!initialFingerprint.Matches(finalFingerprint))
                throw new InvalidDataException("Source changed during import. No installation was published.");

            var orderedFiles = extracted.OrderBy(x => x.Path, StringComparer.Ordinal).ToArray();
            var orderedExcluded = excludedFiles.Order(StringComparer.Ordinal).ToArray();
            Inventory.ValidateEntries(orderedFiles, orderedDirs);

            var presentExpansions = KnownExpansions
                .Where(e => importedGroups.Contains(e.GroupName))
                .Select(e => e.Label)
                .ToArray();

            var editionLabel = presentExpansions.Length == KnownExpansions.Length
                ? "Complete Collection (Base + 7 Expansions + Deluxe)"
                : presentExpansions.Length > 0
                    ? $"Base + {presentExpansions.Length} expansion pack(s)"
                    : "Base Game";

            var nowUtc = DateTime.UtcNow;
            installationManifest = new SnapshotManifest(
                SchemaVersion: 1,
                Kind: "installation",
                Id: id,
                BaseInstallationId: null,
                CreatedUtc: nowUtc,
                Files: orderedFiles,
                ExcludedFiles: orderedExcluded,
                Directories: orderedDirs);

            metadata = new MediaImportMetadata(
                SchemaVersion: 1,
                SourceKind: provider.SourceKind,
                SourceDescription: provider.SourceDescription,
                HeaderSha256: headerSha256,
                CabinetVersionHex: cabinet.VersionHex,
                EditionLabel: editionLabel,
                ImportedGroups: importedGroups.Order(StringComparer.Ordinal).ToArray(),
                PresentExpansions: presentExpansions,
                MissingOptionalGroups: missingOptional.ToArray(),
                Warnings: warnings.ToArray(),
                ImportedFileCount: orderedFiles.Length,
                ImportedBytes: orderedFiles.Sum(f => f.Length),
                Skipped: new MediaImportSkippedSummary(
                    ExcludedGroups: skipExcludedGroup,
                    WebTemplates: skipWebTemplates,
                    ExcludedExtensions: skipExcludedExt,
                    External: skipExternal,
                    Invalid: skipInvalid,
                    UnselectedOptional: skipUnselected),
                ToolVersion: Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0",
                ImportedUtc: nowUtc);

            // Re-read extracted files before publishing, then write manifest.json (SchemaVersion 1) and media-import.json.
            progress?.Invoke(new ImportProgress("verify-install", "", 0));
            _ = new LocalContentStore(stageData, installationManifest.Files, installationManifest.Directories, cancellation, progress);

            using (var metaOut = new FileStream(LocalPaths.Resolve(stage, "media-import.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(metaOut, metadata, Json);
                metaOut.Flush(flushToDisk: true);
            }

            using (var manOut = new FileStream(LocalPaths.Resolve(stage, "manifest.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(manOut, installationManifest, Json);
                manOut.Flush(flushToDisk: true);
            }

            cancellation.ThrowIfCancellationRequested();
            var destination = LocalPaths.Resolve(root, $"base/{installationManifest.Id}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            LocalPaths.NoLinks(stage);
            Directory.Move(stage, destination);
        }
        catch
        {
            if (!options.KeepStagingOnFailure)
                SafeDeleteStageDirectory(stage);
            throw;
        }

        if (!options.CreateSessionAndPointer)
            return new MediaImportResult(installationManifest, metadata, null, null, null, null);

        progress?.Invoke(new ImportProgress("create-profile", "", metadata.ImportedBytes));
        var profile = CreateProfileForMedia(installationManifest.Id, options.KeepStagingOnFailure, cancellation, progress);
        progress?.Invoke(new ImportProgress("create-session", "", metadata.ImportedBytes));
        var session = CreateLegacySession(
            installationManifest.Id,
            profile.Id,
            cancellation,
            progress,
            deleteStagingOnFailure: !options.KeepStagingOnFailure);

        progress?.Invoke(new ImportProgress("preflight", "", metadata.ImportedBytes));
        var preflight = Ts1ContentPreflight.Check(session.BasePath, session.UserPath, options.AssetDirectory);
        if (!preflight.Ok)
            throw new InvalidDataException(preflight.Summary());

        progress?.Invoke(new ImportProgress("finalize", "", metadata.ImportedBytes));
        var pointerPath = WriteFrontendSessionPointer(session);
        return new MediaImportResult(installationManifest, metadata, profile, session, preflight, pointerPath);
    }

    private SnapshotManifest CreateProfileForMedia(
        string installationId,
        bool keepStagingOnFailure,
        CancellationToken cancellation,
        Action<ImportProgress>? progress)
    {
        var store = OpenInstallation(installationId, cancellation);
        var files = store.Entries.Where(x => Inventory.IsNeighborhoodDirectory(x.Path.Split('/')[0])).ToArray();
        if (files.Length == 0) throw new InvalidDataException("No neighborhoods to copy into a profile.");
        var manifest = new SnapshotManifest(1, "profile", Guid.NewGuid().ToString("N"), installationId,
            DateTime.UtcNow, files, [], store.Directories.Where(x => Inventory.IsNeighborhoodDirectory(x.Split('/')[0])).ToArray());
        var stage = BeginStage(manifest.Id);
        try
        {
            Copy(manifest, store.OpenRead, stage, cancellation, progress);
            Publish(stage, manifest, "profiles", cancellation);
            return manifest;
        }
        catch
        {
            if (!keepStagingOnFailure)
                SafeDeleteStageDirectory(stage);
            throw;
        }
    }

    private static string ComputeHeaderSha256(IMediaVolumeProvider provider)
    {
        using var stream = provider.OpenHeader();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            sha.AppendData(buf, 0, read);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static void CheckAvailableDiskSpace(string workspaceRoot, long plannedBytes, bool includeSessionCopy)
    {
        try
        {
            Directory.CreateDirectory(workspaceRoot);
            var driveRoot = Path.GetPathRoot(workspaceRoot);
            if (string.IsNullOrEmpty(driveRoot)) return;
            var drive = new DriveInfo(driveRoot);
            if (!drive.IsReady) return;

            // Base extraction + session copy (when requested) + 64 MiB headroom for manifests/hydration.
            long required = checked(plannedBytes * (includeSessionCopy ? 2L : 1L) + 64L * 1024 * 1024);
            if (drive.AvailableFreeSpace < required)
            {
                double needGb = required / (1024.0 * 1024.0 * 1024.0);
                double availGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                throw new IOException(
                    $"Espaco insuficiente no disco {drive.Name}: necessario ~{needGb:0.00} GB, disponivel {availGb:0.00} GB.");
            }
        }
        catch (IOException)
        {
            throw;
        }
        catch
        {
            // Ignore DriveInfo failures on non-standard mounts/virtual paths.
        }
    }
}
