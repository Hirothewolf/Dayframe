namespace RuntimeLab.Storage;

internal sealed class LocalContentStore : IReadOnlyContentStore
{
    private readonly string root;
    private readonly Dictionary<string, ContentEntry> index;
    public IReadOnlyList<ContentEntry> Entries { get; }
    public IReadOnlyList<string> Directories { get; }

    internal LocalContentStore(string root, ContentEntry[] entries, string[] directories, CancellationToken cancellation,
        Action<ImportProgress>? progress = null)
    {
        this.root = LocalPaths.Root(root);
        Inventory.ValidateEntries(entries, directories);
        var actual = Inventory.Scan(root, false, cancellation, progress);
        if (!actual.Files.SequenceEqual(entries.OrderBy(x => x.Path, StringComparer.Ordinal))
            || !actual.Directories.SequenceEqual(directories.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Snapshot inventory/hash mismatch; reimport into a new installation.");
        Entries = Array.AsReadOnly(entries.ToArray());
        Directories = Array.AsReadOnly(directories.ToArray());
        index = entries.ToDictionary(x => ContentPath.Key(x.Path), StringComparer.Ordinal);
    }

    public Stream OpenRead(string relativePath)
    {
        if (!index.TryGetValue(ContentPath.Key(relativePath), out var entry)) throw new FileNotFoundException("Resource is not in this snapshot.", relativePath);
        var stream = Inventory.Open(root, entry.Path);
        try
        {
            // Verify the same open handle returned to the consumer, not a prior pathname.
            if (Inventory.Hash(stream, entry.Path, CancellationToken.None) != entry)
                throw new InvalidDataException("Resource changed after the snapshot was mounted.");
            stream.Position = 0;
            return new ReadOnlyStream(stream);
        }
        catch { stream.Dispose(); throw; }
    }
}

// Keep FileStream.Name and all writing operations out of the public capability.
internal sealed class ReadOnlyStream(Stream inner) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException("Read-only content stream.");
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read-only content stream.");
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
