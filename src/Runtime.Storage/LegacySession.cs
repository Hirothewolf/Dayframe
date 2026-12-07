using System.Text.Json;

namespace RuntimeLab.Storage;

public sealed record LegacySession(string Id, string InstallationId, string ProfileId, string BasePath, string UserPath);
internal sealed record LegacySessionMarker(int SchemaVersion, string Id, string InstallationId, string ProfileId);

public sealed partial class DataWorkspace
{
    // Explicit compatibility boundary for providers that still require writable physical paths.
    // Copy bytes, never hardlink: writes in the legacy session cannot mutate a published snapshot.
    public LegacySession CreateLegacySession(string installationId, string profileId,
        CancellationToken cancellation = default, Action<ImportProgress>? progress = null,
        bool deleteStagingOnFailure = false)
    {
        var installation = ReadManifest("base", installationId, "installation");
        var profile = ReadManifest("profiles", profileId, "profile");
        if (profile.BaseInstallationId != installationId) throw new InvalidDataException("Profile belongs to another installation.");
        var baseStore = OpenInstallationInternal(installationId, cancellation, progress);
        var userStore = OpenProfileSeed(profileId, cancellation);
        var id = Guid.NewGuid().ToString("N");
        var stage = LocalPaths.Resolve(root, $"imports/staging/{id}");
        try
        {
            Copy(installation, baseStore.OpenRead, LocalPaths.Resolve(stage, "base"), cancellation, progress);
            Copy(profile, userStore.OpenRead, LocalPaths.Resolve(stage, "user"), cancellation, progress);
            var stageBaseData = LocalPaths.Resolve(stage, "base/data");
            var stageUserData = LocalPaths.Resolve(stage, "user/data");
            progress?.Invoke(new ImportProgress("verify-session", "", 0));
            _ = new LocalContentStore(stageBaseData, installation.Files, installation.Directories, cancellation, progress);
            _ = new LocalContentStore(stageUserData, profile.Files, profile.Directories, cancellation, progress);
            HydrateSessionNeighborhoods(stageBaseData, stageUserData, cancellation);
            var resolvedLanguage = WorkspaceLanguage.Resolve(root, envLanguage: null, allowSystemLanguage: false);
            WorkspaceLanguage.EnsureSessionConfigLanguage(stageUserData, resolvedLanguage.Code);
            using (var output = new FileStream(LocalPaths.Resolve(stage, "session.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, new LegacySessionMarker(1, id, installationId, profileId), Json);
                output.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested();
            var destination = LocalPaths.Resolve(root, $"sessions/{id}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(stage, destination);
            return OpenLegacySession(id);
        }
        catch
        {
            if (deleteStagingOnFailure)
                SafeDeleteStageDirectory(stage);
            throw;
        }
    }

    public string WriteFrontendSessionPointer(LegacySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        LocalPaths.Id(session.Id);
        LocalPaths.Id(session.InstallationId);
        LocalPaths.Id(session.ProfileId);

        Directory.CreateDirectory(root);
        var target = LocalPaths.Resolve(root, "frontend-session.json");
        var temp = LocalPaths.Resolve(root, $"frontend-session.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, session, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    public bool TryReadFrontendSessionPointer(out LegacySession? session)
    {
        session = null;
        try
        {
            var target = LocalPaths.Resolve(root, "frontend-session.json");
            if (!File.Exists(target))
                return false;
            using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > 65536)
                return false;
            var pointer = JsonSerializer.Deserialize<LegacySession>(stream);
            if (pointer == null || string.IsNullOrWhiteSpace(pointer.Id))
                return false;
            session = OpenLegacySession(pointer.Id);
            return true;
        }
        catch
        {
            session = null;
            return false;
        }
    }

    internal static void SafeDeleteStageDirectory(string stage)
    {
        try
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of incomplete staging on failure/cancellation.
        }
    }

    /// <summary>
    /// Public wrapper so platform hosts (such as the Android SAF importer) reuse the exact
    /// Spec §5 neighborhood hydration rules (UserData3..7 and expansion house/table templates)
    /// without mutating already-hydrated or played saves.
    /// </summary>
    public static void HydrateNeighborhoods(string baseDataDir, string userDataDir, CancellationToken cancellation = default) =>
        HydrateSessionNeighborhoods(baseDataDir, userDataDir, cancellation);

    /// <summary>
    /// Spec §5 / §13 item 1: creates UserData3..7 from TemplateUserData when absent (never UserData8)
    /// and hydrates factory UserData* folders from present expansion Template* folders without
    /// modifying already-hydrated or played neighborhood saves.
    /// </summary>
    private static void HydrateSessionNeighborhoods(string baseDataDir, string userDataDir, CancellationToken cancellation)
    {
        var templateUserData = FindChildDirectoryCaseInsensitive(baseDataDir, "TemplateUserData");
        if (templateUserData != null)
        {
            for (int n = 3; n <= 7; n++)
            {
                cancellation.ThrowIfCancellationRequested();
                var targetName = $"UserData{n}";
                if (FindChildDirectoryCaseInsensitive(userDataDir, targetName) == null)
                {
                    CopyDirectoryTreeIfMissing(templateUserData, Path.Combine(userDataDir, targetName), cancellation);
                }
            }
        }

        var expansionHouseTemplates = new[]
        {
            "TemplateDowntown",
            "TemplateVacation",
            "TemplateCommunity",
            "TemplateStudiotown",
            "TemplateMagictown"
        };
        var metadataPriorityTemplates = new[]
        {
            "TemplateMagictown",
            "TemplateStudiotown",
            "TemplateCommunity"
        };
        var rootMetadataNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LotLocations.iff",
            "LotZoning.iff",
            "StreetNames.iff"
        };
        var unleashedFamTemplate = FindChildDirectoryCaseInsensitive(baseDataDir, "TemplateFamilyUnleashed");

        foreach (var udDir in Directory.EnumerateDirectories(userDataDir).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var udName = Path.GetFileName(udDir);
            if (udName == null || !Inventory.IsNeighborhoodDirectory(udName))
                continue;

            var housesDir = Path.Combine(udDir, "Houses");
            Directory.CreateDirectory(housesDir);

            // Hydrate missing expansion house/description IFFs into <UD>/Houses/.
            foreach (var tplName in expansionHouseTemplates)
            {
                var tplDir = FindChildDirectoryCaseInsensitive(baseDataDir, tplName);
                if (tplDir == null) continue;

                foreach (var file in Directory.EnumerateFiles(tplDir, "*.iff").Order(StringComparer.Ordinal))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var fileName = Path.GetFileName(file);
                    if (rootMetadataNames.Contains(fileName))
                        continue;

                    if (FindChildFileCaseInsensitive(housesDir, fileName) == null)
                        File.Copy(file, Path.Combine(housesDir, fileName), overwrite: false);
                }
            }

            // Hydrate Unleashed Patch/*.FAM only if not already present or already imported.
            if (unleashedFamTemplate != null)
            {
                var patchDir = Path.Combine(udDir, "Patch");
                var importedDir = Path.Combine(patchDir, "Imported");
                foreach (var fam in Directory.EnumerateFiles(unleashedFamTemplate, "*.FAM").Order(StringComparer.Ordinal))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var famName = Path.GetFileName(fam);
                    bool alreadyPresent = FindChildFileCaseInsensitive(patchDir, famName) != null
                        || FindChildFileCaseInsensitive(importedDir, famName) != null;
                    if (!alreadyPresent)
                    {
                        Directory.CreateDirectory(patchDir);
                        File.Copy(fam, Path.Combine(patchDir, famName), overwrite: false);
                    }
                }
            }

            // Hydrate root neighborhood tables (LotLocations/LotZoning/StreetNames) only when LotLocations.iff
            // is absent (factory CAB UserData), selecting the highest-expansion template available.
            if (FindChildFileCaseInsensitive(udDir, "LotLocations.iff") == null)
            {
                foreach (var metaFile in new[] { "LotLocations.iff", "LotZoning.iff", "StreetNames.iff" })
                {
                    string? src = null;
                    foreach (var tplName in metadataPriorityTemplates)
                    {
                        var tplDir = FindChildDirectoryCaseInsensitive(baseDataDir, tplName);
                        if (tplDir == null) continue;
                        src = FindChildFileCaseInsensitive(tplDir, metaFile);
                        if (src != null) break;
                    }

                    if (src == null && metaFile.Equals("LotLocations.iff", StringComparison.OrdinalIgnoreCase))
                    {
                        var gd = FindChildDirectoryCaseInsensitive(baseDataDir, "GameData");
                        if (gd != null) src = FindChildFileCaseInsensitive(gd, metaFile);
                    }
                    if (src == null && metaFile.Equals("LotZoning.iff", StringComparison.OrdinalIgnoreCase) && templateUserData != null)
                    {
                        src = FindChildFileCaseInsensitive(templateUserData, metaFile);
                    }

                    if (src != null)
                    {
                        var existing = FindChildFileCaseInsensitive(udDir, metaFile);
                        var dest = existing ?? Path.Combine(udDir, metaFile);
                        File.Copy(src, dest, overwrite: true);
                    }
                }
            }
        }
    }

    private static string? FindChildDirectoryCaseInsensitive(string parent, string name)
    {
        if (!Directory.Exists(parent)) return null;
        foreach (var dir in Directory.EnumerateDirectories(parent))
        {
            if (string.Equals(Path.GetFileName(dir), name, StringComparison.OrdinalIgnoreCase))
                return dir;
        }
        return null;
    }

    private static string? FindChildFileCaseInsensitive(string parent, string name)
    {
        if (!Directory.Exists(parent)) return null;
        foreach (var file in Directory.EnumerateFiles(parent))
        {
            if (string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase))
                return file;
        }
        return null;
    }

    private static void CopyDirectoryTreeIfMissing(string sourceDir, string targetDir, CancellationToken cancellation)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDir).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            LocalPaths.NoLinks(entry);
            var name = Path.GetFileName(entry);
            var dest = Path.Combine(targetDir, name);
            if (Directory.Exists(entry))
            {
                CopyDirectoryTreeIfMissing(entry, dest, cancellation);
            }
            else if (!File.Exists(dest))
            {
                File.Copy(entry, dest, overwrite: false);
            }
        }
    }

    public LegacySession OpenLegacySession(string id)
    {
        LocalPaths.Id(id);
        var sessionRoot = LocalPaths.Resolve(root, $"sessions/{id}");
        using var file = Inventory.Open(sessionRoot, "session.json");
        if (file.Length > 4096) throw new InvalidDataException("Invalid session marker size.");
        var marker = JsonSerializer.Deserialize<LegacySessionMarker>(file) ?? throw new InvalidDataException("Missing session marker.");
        if (marker.SchemaVersion != 1 || marker.Id != id) throw new InvalidDataException("Session identity mismatch.");
        LocalPaths.Id(marker.InstallationId);
        LocalPaths.Id(marker.ProfileId);
        var basePath = LocalPaths.Resolve(sessionRoot, "base/data");
        var userPath = LocalPaths.Resolve(sessionRoot, "user/data");
        ValidateSessionTree(basePath);
        ValidateSessionTree(userPath);
        return new LegacySession(id, marker.InstallationId, marker.ProfileId, basePath, userPath);
    }

    private static void ValidateSessionTree(string path)
    {
        LocalPaths.NoLinks(path);
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out var dir))
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(dir))
            {
                ContentPath.Normalize(Path.GetRelativePath(path, item));
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Session contains a redirected path.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(item);
            }
        }
    }
}
