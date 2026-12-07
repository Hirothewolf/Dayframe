using System.Text.Json;

namespace RuntimeLab.Storage;

public sealed partial class DataWorkspace
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string root;

    public DataWorkspace(string root) => this.root = LocalPaths.Root(root);

    public SnapshotManifest Import(string source, CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        source = LocalPaths.Root(source);
        LocalPaths.Disjoint(source, root);
        var inventory = Inventory.Inspect(source, cancellation, progress);
        var manifest = new SnapshotManifest(1, "installation", Guid.NewGuid().ToString("N"), null,
            DateTime.UtcNow, inventory.Files, inventory.ExcludedFiles, inventory.Directories);
        var stage = BeginStage(manifest.Id);
        Copy(manifest, path => Inventory.Open(source, path), stage, cancellation, progress);
        // Catch additions, removals and edits during import; a live source is never trusted as a snapshot.
        var final = Inventory.Inspect(source, cancellation, progress);
        if (!inventory.Files.SequenceEqual(final.Files) || !inventory.ExcludedFiles.SequenceEqual(final.ExcludedFiles)
            || !inventory.Directories.SequenceEqual(final.Directories))
            throw new InvalidDataException("Source changed during import. No installation was published.");
        Publish(stage, manifest, "base", cancellation);
        return manifest;
    }

    public IReadOnlyContentStore OpenInstallation(string id, CancellationToken cancellation = default) =>
        OpenInstallationInternal(id, cancellation, progress: null);

    internal IReadOnlyContentStore OpenInstallationInternal(string id, CancellationToken cancellation, Action<ImportProgress>? progress)
    {
        var manifest = ReadManifest("base", id, "installation");
        return new LocalContentStore(LocalPaths.Resolve(root, $"base/{id}/data"), manifest.Files, manifest.Directories, cancellation, progress);
    }

    public SnapshotManifest CreateProfile(string installationId, CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        var store = OpenInstallationInternal(installationId, cancellation, progress);
        var files = store.Entries.Where(x => Inventory.IsNeighborhoodDirectory(x.Path.Split('/')[0])).ToArray();
        if (files.Length == 0) throw new InvalidDataException("No neighborhoods to copy into a profile.");
        var manifest = new SnapshotManifest(1, "profile", Guid.NewGuid().ToString("N"), installationId,
            DateTime.UtcNow, files, [], store.Directories.Where(x => Inventory.IsNeighborhoodDirectory(x.Split('/')[0])).ToArray());
        var stage = BeginStage(manifest.Id);
        Copy(manifest, store.OpenRead, stage, cancellation, progress);
        Publish(stage, manifest, "profiles", cancellation);
        return manifest;
    }

    public IReadOnlyContentStore OpenProfileSeed(string id, CancellationToken cancellation = default)
    {
        var manifest = ReadManifest("profiles", id, "profile");
        return new LocalContentStore(LocalPaths.Resolve(root, $"profiles/{id}/data"), manifest.Files, manifest.Directories, cancellation);
    }

    private SnapshotManifest ReadManifest(string area, string id, string kind)
    {
        LocalPaths.Id(id);
        var path = LocalPaths.Resolve(root, $"{area}/{id}/manifest.json");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 64 * 1024 * 1024) throw new InvalidDataException("Manifest exceeds 64 MiB.");
        var manifest = JsonSerializer.Deserialize<SnapshotManifest>(stream)
            ?? throw new InvalidDataException("Missing manifest.");
        if (manifest.SchemaVersion != 1 || manifest.Id != id || manifest.Kind != kind
            || manifest.ExcludedFiles == null || (kind == "installation" && manifest.BaseInstallationId != null))
            throw new InvalidDataException("Manifest identity/schema mismatch.");
        if (kind == "profile") LocalPaths.Id(manifest.BaseInstallationId ?? "");
        Inventory.ValidateEntries(manifest.Files, manifest.Directories);
        return manifest;
    }

    private string BeginStage(string id)
    {
        var stage = LocalPaths.Resolve(root, $"imports/staging/{id}");
        if (Directory.Exists(stage) || File.Exists(stage)) throw new IOException("Staging ID already exists.");
        Directory.CreateDirectory(LocalPaths.Resolve(stage, "data"));
        return stage;
    }

    private static void Copy(SnapshotManifest manifest, Func<string, Stream> open, string stage,
        CancellationToken cancellation, Action<ImportProgress>? progress)
    {
        var data = LocalPaths.Resolve(stage, "data");
        foreach (var dir in manifest.Directories)
        {
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(LocalPaths.Resolve(data, dir));
        }
        foreach (var entry in manifest.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            var destination = LocalPaths.Resolve(data, entry.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = open(entry.Path);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (Inventory.Hash(input, entry.Path, cancellation, progress, output) != entry)
                throw new InvalidDataException($"Source changed while copying: {entry.Path}");
            output.Flush(flushToDisk: true);
        }
    }

    private void Publish(string stage, SnapshotManifest manifest, string area, CancellationToken cancellation)
    {
        // Re-read destination bytes before writing the completion record.
        _ = new LocalContentStore(LocalPaths.Resolve(stage, "data"), manifest.Files, manifest.Directories, cancellation);
        using (var output = new FileStream(LocalPaths.Resolve(stage, "manifest.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, manifest, Json);
            output.Flush(flushToDisk: true);
        }
        cancellation.ThrowIfCancellationRequested();
        var destination = LocalPaths.Resolve(root, $"{area}/{manifest.Id}");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        LocalPaths.NoLinks(stage);
        Directory.Move(stage, destination);
        // Failed/cancelled runs retain isolated staging for diagnosis. Nothing deletes source data.
        // Rename is on one workspace volume; power-loss durability still needs platform-specific testing.
    }
}
