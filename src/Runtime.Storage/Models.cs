namespace RuntimeLab.Storage;

public sealed record ContentEntry(string Path, long Length, string Sha256);
public sealed record ImportProgress(string Phase, string RelativePath, long Bytes);
public sealed record SourceInventory(ContentEntry[] Files, string[] ExcludedFiles, string[] Directories)
{
    public long TotalBytes => Files.Sum(x => x.Length);
    public string Validation => "Layout and basic IFF/FAR headers only; not proof of complete or playable TS1 data.";
}

public sealed record SnapshotManifest(
    int SchemaVersion,
    string Kind,
    string Id,
    string? BaseInstallationId,
    DateTime CreatedUtc,
    ContentEntry[] Files,
    string[] ExcludedFiles,
    string[] Directories);

public interface IReadOnlyContentStore
{
    IReadOnlyList<ContentEntry> Entries { get; }
    IReadOnlyList<string> Directories { get; }
    Stream OpenRead(string relativePath);
}
