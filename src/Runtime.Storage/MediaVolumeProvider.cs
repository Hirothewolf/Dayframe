using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace RuntimeLab.Storage;

public sealed record MediaVolumeStamp(string Name, long Length, long LastWriteUtcTicks);

public sealed record MediaSourceFingerprint(string SourceKind, MediaVolumeStamp[] Stamps)
{
    public bool Matches(MediaSourceFingerprint other)
    {
        if (other is null || !string.Equals(SourceKind, other.SourceKind, StringComparison.Ordinal))
            return false;
        if (Stamps.Length != other.Stamps.Length)
            return false;
        for (int i = 0; i < Stamps.Length; i++)
        {
            if (Stamps[i] != other.Stamps[i])
                return false;
        }
        return true;
    }
}

public interface IMediaVolumeProvider : IDisposable
{
    string SourceDescription { get; }
    string SourceKind { get; }
    Stream OpenHeader();
    bool VolumeExists(int volumeNumber);
    long GetVolumeLength(int volumeNumber);
    Stream OpenVolume(int volumeNumber);
    MediaSourceFingerprint CaptureFingerprint();
}

public static class MediaVolumeProviders
{
    public static IMediaVolumeProvider Open(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var full = LocalPaths.Root(sourcePath);
        if (File.Exists(full))
            return new ZipMediaVolumeProvider(full);
        if (Directory.Exists(full))
            return new DirectoryMediaVolumeProvider(full);
        throw new FileNotFoundException($"Fonte da midia nao encontrada: {full}", full);
    }

    public static string DetectSourceKind(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var full = LocalPaths.Root(sourcePath);
        if (File.Exists(full))
        {
            try
            {
                using var zip = new ZipMediaVolumeProvider(full);
                return zip.SourceKind;
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                return "unknown";
            }
        }

        if (!Directory.Exists(full))
            return "unknown";

        var roots = Directory.EnumerateDirectories(full).Select(Path.GetFileName).ToArray();
        if (roots.Any(x => string.Equals(x, "GameData", StringComparison.OrdinalIgnoreCase))
            && roots.Any(x => x != null && Inventory.IsNeighborhoodDirectory(x)))
        {
            return "extracted-directory";
        }

        try
        {
            using var dir = new DirectoryMediaVolumeProvider(full);
            return dir.SourceKind;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return "unknown";
        }
    }
}

public sealed class DirectoryMediaVolumeProvider : IMediaVolumeProvider
{
    private readonly string _cabinetDirectory;
    private readonly string _headerPath;
    private readonly Dictionary<int, string> _volumePaths;
    private bool _disposed;

    public DirectoryMediaVolumeProvider(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var root = LocalPaths.Root(sourcePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Pasta da midia nao encontrada: {root}");

        var (cabinetDirectory, headerPath) = LocateCabinetDirectory(root);
        LocalPaths.NoLinks(cabinetDirectory);
        LocalPaths.NoLinks(headerPath);

        _cabinetDirectory = cabinetDirectory;
        _headerPath = headerPath;
        _volumePaths = DiscoverVolumes(cabinetDirectory);
    }

    public string CabinetDirectory => _cabinetDirectory;

    public string SourceDescription => _cabinetDirectory;

    public string SourceKind => "media-directory";

    public Stream OpenHeader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LocalPaths.NoLinks(_headerPath);
        return new FileStream(_headerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public bool VolumeExists(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (volumeNumber < 1 || !_volumePaths.TryGetValue(volumeNumber, out var path))
            return false;

        LocalPaths.NoLinks(path);
        return File.Exists(path);
    }

    public long GetVolumeLength(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var path = ResolveVolumePath(volumeNumber);
        return new FileInfo(path).Length;
    }

    public Stream OpenVolume(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var path = ResolveVolumePath(volumeNumber);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public MediaSourceFingerprint CaptureFingerprint()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LocalPaths.NoLinks(_headerPath);
        var stamps = new List<MediaVolumeStamp>(1 + _volumePaths.Count);
        var hdrInfo = new FileInfo(_headerPath);
        if (!hdrInfo.Exists)
            throw new InvalidDataException("Arquivo data1.hdr desapareceu durante a importacao.");
        stamps.Add(new MediaVolumeStamp("data1.hdr", hdrInfo.Length, hdrInfo.LastWriteTimeUtc.Ticks));

        foreach (var kv in _volumePaths.OrderBy(k => k.Key))
        {
            LocalPaths.NoLinks(kv.Value);
            var fi = new FileInfo(kv.Value);
            if (!fi.Exists)
                throw new InvalidDataException($"Volume ausente: data{kv.Key}.cab.");
            stamps.Add(new MediaVolumeStamp($"data{kv.Key}.cab", fi.Length, fi.LastWriteTimeUtc.Ticks));
        }

        return new MediaSourceFingerprint(SourceKind, stamps.ToArray());
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private string ResolveVolumePath(int volumeNumber)
    {
        if (volumeNumber < 1 || !_volumePaths.TryGetValue(volumeNumber, out var path))
            throw new InvalidDataException($"Volume ausente: data{volumeNumber}.cab.");

        LocalPaths.NoLinks(path);
        if (!File.Exists(path))
            throw new InvalidDataException($"Volume ausente: data{volumeNumber}.cab.");

        return path;
    }

    private static (string CabinetDirectory, string HeaderPath) LocateCabinetDirectory(string root)
    {
        var directHeader = FindFileCaseInsensitive(root, "data1.hdr");
        if (directHeader != null)
            return (root, directHeader);

        string? setupDir = null;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            if (string.Equals(Path.GetFileName(dir), "Setup", StringComparison.OrdinalIgnoreCase))
            {
                if (setupDir != null)
                    throw new InvalidDataException($"Colisao de nomes para subpasta Setup em {root}.");
                setupDir = dir;
            }
        }

        if (setupDir != null)
        {
            LocalPaths.NoLinks(setupDir);
            var setupHeader = FindFileCaseInsensitive(setupDir, "data1.hdr");
            if (setupHeader != null)
                return (setupDir, setupHeader);
        }

        throw new InvalidDataException($"Arquivo data1.hdr nao encontrado em {root} nem na subpasta Setup.");
    }

    private static string? FindFileCaseInsensitive(string directory, string fileName)
    {
        string? match = null;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            if (string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
            {
                if (match != null)
                    throw new InvalidDataException($"Colisao de nomes para {fileName} em {directory}.");
                match = file;
            }
        }

        return match;
    }

    private static Dictionary<int, string> DiscoverVolumes(string cabinetDirectory)
    {
        var volumes = new Dictionary<int, string>();
        foreach (var file in Directory.EnumerateFiles(cabinetDirectory))
        {
            if (TryParseVolumeNumber(Path.GetFileName(file), out var number))
            {
                if (!volumes.TryAdd(number, file))
                    throw new InvalidDataException($"Colisao de nomes para data{number}.cab em {cabinetDirectory}.");
            }
        }

        return volumes;
    }

    internal static bool TryParseVolumeNumber(string name, out int number)
    {
        number = 0;
        if (name.Length <= 8
            || !name.StartsWith("data", StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var digits = name[4..^4];
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
            return false;

        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number)
            || number < 1
            || number.ToString(CultureInfo.InvariantCulture) != digits)
        {
            number = 0;
            return false;
        }

        return true;
    }
}

/// <summary>
/// Read-only provider for InstallShield CAB media stored inside a .zip archive (standard ZIP and ZIP64).
/// Opens stored (Method 0) .cab volumes as seekable read-only windows over the underlying .zip file
/// without extracting the archive to disk or loading volumes into memory.
/// </summary>
public sealed class ZipMediaVolumeProvider : IMediaVolumeProvider
{
    private const uint EndOfCentralDirSig = 0x06054B50u;
    private const uint Zip64LocatorSig = 0x07064B50u;
    private const uint Zip64EndOfCentralDirSig = 0x06064B50u;
    private const uint CentralDirHeaderSig = 0x02014B50u;
    private const uint LocalFileHeaderSig = 0x04034B50u;
    private const ushort MethodStored = 0;
    private const ushort MethodDeflate = 8;
    private const int MaxCentralDirEntries = 200_000;

    private sealed record ZipEntrySpan(
        string FullName,
        ushort CompressionMethod,
        long DataOffset,
        long CompressedLength,
        long UncompressedLength);

    private readonly string _zipPath;
    private readonly long _zipLength;
    private readonly ZipEntrySpan _headerEntry;
    private readonly Dictionary<int, ZipEntrySpan> _volumes;
    private bool _disposed;

    public ZipMediaVolumeProvider(string zipPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

        var full = LocalPaths.Root(zipPath);
        if (!File.Exists(full))
            throw new FileNotFoundException($"Arquivo .zip da midia nao encontrado: {full}", full);

        LocalPaths.NoLinks(full);
        _zipPath = full;

        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        _zipLength = fs.Length;
        var entries = ParseCentralDirectory(fs);

        var headerCandidates = entries
            .Where(e => string.Equals(GetZipFileName(e.FullName), "data1.hdr", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (headerCandidates.Length == 0)
            throw new InvalidDataException($"Arquivo data1.hdr nao encontrado dentro do .zip: {full}");

        // Prefer Setup/data1.hdr or root data1.hdr; reject ambiguous multiple matches.
        var preferred = headerCandidates
            .Where(e => IsPreferredHeaderLocation(e.FullName))
            .ToArray();

        ZipEntrySpan headerEntry;
        if (preferred.Length == 1)
            headerEntry = preferred[0];
        else if (headerCandidates.Length == 1)
            headerEntry = headerCandidates[0];
        else
            throw new InvalidDataException($"Multiplas entradas data1.hdr encontradas no .zip: {full}");

        _headerEntry = ResolveDataOffset(fs, headerEntry);
        var prefix = GetZipDirectoryPrefix(headerEntry.FullName);

        _volumes = new Dictionary<int, ZipEntrySpan>();
        foreach (var entry in entries)
        {
            if (!string.Equals(GetZipDirectoryPrefix(entry.FullName), prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var fileName = GetZipFileName(entry.FullName);
            if (!DirectoryMediaVolumeProvider.TryParseVolumeNumber(fileName, out var number))
                continue;

            var resolved = ResolveDataOffset(fs, entry);
            if (!_volumes.TryAdd(number, resolved))
                throw new InvalidDataException($"Colisao de nomes para data{number}.cab dentro do .zip: {full}");
        }
    }

    public string ZipPath => _zipPath;

    public string SourceDescription => _zipPath;

    public string SourceKind => "media-zip";

    public Stream OpenHeader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LocalPaths.NoLinks(_zipPath);

        if (_headerEntry.UncompressedLength < InstallShieldCabReader.MinHeaderLength
            || _headerEntry.UncompressedLength > InstallShieldCabReader.MaxHeaderLength)
        {
            throw new InvalidDataException(
                $"Tamanho invalido para data1.hdr no .zip: {_headerEntry.UncompressedLength} bytes.");
        }

        if (_headerEntry.CompressionMethod == MethodStored)
        {
            var fs = new FileStream(_zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return new SubReadStream(fs, _headerEntry.DataOffset, _headerEntry.UncompressedLength, leaveOpen: false);
        }

        if (_headerEntry.CompressionMethod == MethodDeflate)
        {
            using var fs = new FileStream(_zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var window = new SubReadStream(fs, _headerEntry.DataOffset, _headerEntry.CompressedLength, leaveOpen: true);
            using var deflate = new DeflateStream(window, CompressionMode.Decompress, leaveOpen: true);
            var expected = checked((int)_headerEntry.UncompressedLength);
            var buffer = new byte[expected];
            int filled = 0;
            while (filled < expected)
            {
                int read = deflate.Read(buffer, filled, expected - filled);
                if (read == 0)
                    throw new InvalidDataException($"Entrada data1.hdr truncada no .zip (esperado {expected} B, lido {filled} B).");
                filled += read;
            }
            if (deflate.ReadByte() != -1)
                throw new InvalidDataException("Entrada data1.hdr excede o tamanho descomprimido declarado no .zip.");
            return new MemoryStream(buffer, writable: false);
        }

        throw new InvalidDataException(
            $"Metodo de compressao ZIP nao suportado ({_headerEntry.CompressionMethod}) para data1.hdr em {_zipPath}.");
    }

    public bool VolumeExists(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return volumeNumber >= 1 && _volumes.ContainsKey(volumeNumber);
    }

    public long GetVolumeLength(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var entry = ResolveVolumeEntry(volumeNumber);
        return entry.UncompressedLength;
    }

    public Stream OpenVolume(int volumeNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LocalPaths.NoLinks(_zipPath);
        var entry = ResolveVolumeEntry(volumeNumber);
        if (entry.CompressionMethod != MethodStored)
        {
            throw new InvalidDataException(
                $"Volume data{volumeNumber}.cab no .zip esta comprimido (metodo {entry.CompressionMethod}); " +
                "volumes .cab no .zip devem estar armazenados sem compressao (metodo 0) para leitura em fluxo com seek.");
        }

        var fs = new FileStream(_zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new SubReadStream(fs, entry.DataOffset, entry.UncompressedLength, leaveOpen: false);
    }

    public MediaSourceFingerprint CaptureFingerprint()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LocalPaths.NoLinks(_zipPath);
        var fi = new FileInfo(_zipPath);
        if (!fi.Exists)
            throw new InvalidDataException($"Arquivo .zip desapareceu durante a importacao: {_zipPath}");
        return new MediaSourceFingerprint(
            SourceKind,
            [new MediaVolumeStamp(Path.GetFileName(_zipPath), fi.Length, fi.LastWriteTimeUtc.Ticks)]);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private ZipEntrySpan ResolveVolumeEntry(int volumeNumber)
    {
        if (volumeNumber < 1 || !_volumes.TryGetValue(volumeNumber, out var entry))
            throw new InvalidDataException($"Volume ausente no .zip: data{volumeNumber}.cab.");
        return entry;
    }

    private ZipEntrySpan ResolveDataOffset(FileStream fs, ZipEntrySpan cdEntry)
    {
        long lfhOffset = cdEntry.DataOffset;
        if (lfhOffset < 0 || lfhOffset + 30 > _zipLength)
            throw new InvalidDataException($"Cabecalho local ZIP fora dos limites para '{cdEntry.FullName}'.");

        Span<byte> lfh = stackalloc byte[30];
        fs.Position = lfhOffset;
        fs.ReadExactly(lfh);

        uint sig = BinaryPrimitives.ReadUInt32LittleEndian(lfh[0..4]);
        if (sig != LocalFileHeaderSig)
            throw new InvalidDataException($"Assinatura de cabecalho local ZIP invalida para '{cdEntry.FullName}'.");

        ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh[26..28]);
        ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh[28..30]);
        long dataOffset = checked(lfhOffset + 30L + nameLen + extraLen);

        if (dataOffset < 0 || cdEntry.CompressedLength < 0 || dataOffset + cdEntry.CompressedLength > _zipLength)
            throw new InvalidDataException($"Dados da entrada ZIP '{cdEntry.FullName}' excedem o tamanho do arquivo .zip.");

        return cdEntry with { DataOffset = dataOffset };
    }

    private List<ZipEntrySpan> ParseCentralDirectory(FileStream fs)
    {
        if (fs.Length < 22)
            throw new InvalidDataException($"Arquivo .zip truncado ou invalido: {_zipPath}");

        int tailLen = (int)Math.Min(fs.Length, 22 + 65535);
        long tailStart = fs.Length - tailLen;
        byte[] tail = new byte[tailLen];
        fs.Position = tailStart;
        fs.ReadExactly(tail);

        int eocdPos = -1;
        for (int i = tailLen - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == EndOfCentralDirSig)
            {
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
                if (i + 22 + commentLen == tailLen)
                {
                    eocdPos = i;
                    break;
                }
            }
        }

        if (eocdPos < 0)
            throw new InvalidDataException($"Diretorio central ZIP nao encontrado em {_zipPath}.");

        long eocdFileOffset = tailStart + eocdPos;
        ulong totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdPos + 10, 2));
        ulong cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 12, 4));
        ulong cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 16, 4));

        // ZIP64 End of Central Directory Locator is immediately before EOCD if present.
        if (eocdFileOffset >= 20
            && (totalEntries == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF))
        {
            Span<byte> loc = stackalloc byte[20];
            fs.Position = eocdFileOffset - 20;
            fs.ReadExactly(loc);
            if (BinaryPrimitives.ReadUInt32LittleEndian(loc[0..4]) == Zip64LocatorSig)
            {
                ulong z64Offset = BinaryPrimitives.ReadUInt64LittleEndian(loc[8..16]);
                if (z64Offset + 56 > (ulong)fs.Length)
                    throw new InvalidDataException($"Cabecalho ZIP64 fora dos limites em {_zipPath}.");
                Span<byte> z64 = stackalloc byte[56];
                fs.Position = checked((long)z64Offset);
                fs.ReadExactly(z64);
                if (BinaryPrimitives.ReadUInt32LittleEndian(z64[0..4]) != Zip64EndOfCentralDirSig)
                    throw new InvalidDataException($"Assinatura ZIP64 invalida em {_zipPath}.");
                totalEntries = BinaryPrimitives.ReadUInt64LittleEndian(z64[32..40]);
                cdSize = BinaryPrimitives.ReadUInt64LittleEndian(z64[40..48]);
                cdOffset = BinaryPrimitives.ReadUInt64LittleEndian(z64[48..56]);
            }
        }

        if (totalEntries > MaxCentralDirEntries)
            throw new InvalidDataException($"Numero de entradas ZIP ({totalEntries}) excede o limite seguro ({MaxCentralDirEntries}).");
        if (cdOffset + cdSize > (ulong)fs.Length)
            throw new InvalidDataException($"Diretorio central ZIP fora dos limites de {_zipPath}.");
        if (cdSize > 64UL * 1024 * 1024)
            throw new InvalidDataException($"Diretorio central ZIP excede 64 MiB em {_zipPath}.");

        byte[] cd = new byte[checked((int)cdSize)];
        fs.Position = checked((long)cdOffset);
        fs.ReadExactly(cd);

        var result = new List<ZipEntrySpan>(checked((int)totalEntries));
        int p = 0;
        for (ulong i = 0; i < totalEntries; i++)
        {
            if (p + 46 > cd.Length)
                throw new InvalidDataException($"Diretorio central ZIP truncado na entrada {i} em {_zipPath}.");
            if (BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(p, 4)) != CentralDirHeaderSig)
                throw new InvalidDataException($"Assinatura de entrada do diretorio central ZIP invalida na entrada {i}.");

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(p + 8, 2));
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(p + 10, 2));
            ulong compSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(p + 20, 4));
            ulong uncompSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(p + 24, 4));
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(p + 28, 2));
            ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(p + 30, 2));
            ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(p + 32, 2));
            ulong lfhOffset = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(p + 42, 4));

            int next = p + 46 + nameLen + extraLen + commentLen;
            if (next > cd.Length)
                throw new InvalidDataException($"Entrada ZIP #{i} truncada no diretorio central.");

            bool utf8 = (flags & 0x0800) != 0;
            string name = (utf8 ? Encoding.UTF8 : Encoding.Latin1).GetString(cd, p + 46, nameLen).Replace('\\', '/');

            if (extraLen > 0 && (compSize == 0xFFFFFFFF || uncompSize == 0xFFFFFFFF || lfhOffset == 0xFFFFFFFF))
            {
                ReadZip64Extra(cd.AsSpan(p + 46 + nameLen, extraLen), ref uncompSize, ref compSize, ref lfhOffset);
            }

            result.Add(new ZipEntrySpan(
                FullName: name,
                CompressionMethod: method,
                DataOffset: checked((long)lfhOffset),
                CompressedLength: checked((long)compSize),
                UncompressedLength: checked((long)uncompSize)));

            p = next;
        }

        return result;
    }

    private static void ReadZip64Extra(ReadOnlySpan<byte> extra, ref ulong uncompSize, ref ulong compSize, ref ulong lfhOffset)
    {
        int o = 0;
        while (o + 4 <= extra.Length)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(o, 2));
            ushort size = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(o + 2, 2));
            o += 4;
            if (o + size > extra.Length)
                break;

            if (id == 0x0001)
            {
                int f = o;
                int end = o + size;
                if (uncompSize == 0xFFFFFFFF && f + 8 <= end)
                {
                    uncompSize = BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(f, 8));
                    f += 8;
                }
                if (compSize == 0xFFFFFFFF && f + 8 <= end)
                {
                    compSize = BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(f, 8));
                    f += 8;
                }
                if (lfhOffset == 0xFFFFFFFF && f + 8 <= end)
                {
                    lfhOffset = BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(f, 8));
                }
                break;
            }

            o += size;
        }
    }

    private static string GetZipFileName(string fullName)
    {
        var trimmed = fullName.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    private static string GetZipDirectoryPrefix(string fullName)
    {
        var trimmed = fullName.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[..slash] : string.Empty;
    }

    private static bool IsPreferredHeaderLocation(string fullName)
    {
        var prefix = GetZipDirectoryPrefix(fullName);
        if (prefix.Length == 0)
            return true;
        if (string.Equals(prefix, "Setup", StringComparison.OrdinalIgnoreCase))
            return true;
        return prefix.EndsWith("/Setup", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SubReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _start;
        private readonly long _length;
        private readonly bool _leaveOpen;
        private long _position;
        private bool _disposed;

        public SubReadStream(Stream inner, long start, long length, bool leaveOpen)
        {
            _inner = inner;
            _start = start;
            _length = length;
            _leaveOpen = leaveOpen;
            _inner.Position = start;
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long remaining = _length - _position;
            if (remaining <= 0)
                return 0;

            int toRead = (int)Math.Min(buffer.Length, remaining);
            long target = _start + _position;
            if (_inner.Position != target)
                _inner.Position = target;

            int read = _inner.Read(buffer[..toRead]);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (next < 0)
                throw new IOException("Tentativa de seek antes do inicio da entrada ZIP.");
            _position = Math.Min(next, _length);
            _inner.Position = _start + _position;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing && !_leaveOpen)
                    _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
