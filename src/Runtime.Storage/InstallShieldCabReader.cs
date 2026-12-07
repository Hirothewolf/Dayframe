using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RuntimeLab.Storage;

public sealed record RuntimeMediaGroupMapping(
    string GroupName,
    string TargetDirectory,
    bool Required,
    string Category);

public sealed record InstallShieldVolumeInfo(
    int VolumeNumber,
    long Length,
    uint DataOffset,
    uint FirstFileIndex,
    uint LastFileIndex);

public sealed record InstallShieldGroupInfo(
    string Name,
    long ExpandedBytes,
    long CompressedBytes,
    ushort Attributes,
    uint FirstFileIndex,
    uint LastFileIndex,
    int FileCount);

public sealed record InstallShieldComponentInfo(
    string Name,
    string[] Groups);

public sealed record InstallShieldFileEntry(
    int Index,
    string GroupName,
    string DirectoryName,
    string FileName,
    string GroupRelativePath,
    ushort Flags,
    long ExpandedLength,
    long CompressedLength,
    long DataOffset,
    string DescriptorMd5,
    ushort DirectoryIndex,
    ushort DosDate,
    ushort DosTime,
    uint LinkPrev,
    uint LinkNext,
    byte LinkFlags,
    int Volume,
    int HeadIndex,
    bool IsInvalid,
    bool IsLink,
    bool IsExternal,
    bool IsSplit)
{
    public bool IsCompressed => (Flags & InstallShieldCabReader.FlagCompressed) != 0;
}

public sealed record InstallShieldCabinetInfo(
    string SourceDescription,
    uint Signature,
    uint Version,
    string VersionHex,
    int DirectoryCount,
    int FileCount,
    int GroupCount,
    int ComponentCount,
    int SplitFileCount,
    int LinkFileCount,
    int ExternalFileCount,
    int InvalidFileCount,
    long TotalExpandedBytes,
    long TotalCompressedBytes,
    IReadOnlyList<string> Directories,
    IReadOnlyList<InstallShieldVolumeInfo> Volumes,
    IReadOnlyList<InstallShieldGroupInfo> Groups,
    IReadOnlyList<InstallShieldComponentInfo> Components,
    IReadOnlyList<InstallShieldFileEntry> Files);

public sealed record InstallShieldStreamResult(
    int Index,
    long ExpandedBytes,
    string Md5,
    string? Sha256);

public sealed record InstallShieldVerificationFailure(
    int Index,
    string GroupName,
    string GroupRelativePath,
    string Reason);

public sealed record InstallShieldVerificationReport(
    int TotalEntries,
    int VerifiedMd5Count,
    int Md5MismatchCount,
    int SkippedExternalCount,
    int SkippedInvalidCount,
    long VerifiedExpandedBytes,
    IReadOnlyList<InstallShieldStreamResult> VerifiedEntries,
    IReadOnlyList<InstallShieldVerificationFailure> Failures);

public static class InstallShieldCabReader
{
    public const uint ExpectedSignature = 0x28635349u; // "ISc(" em little-endian: 49 53 63 28
    public const uint ExpectedVersion = 0x0100600Cu;

    public const ushort FlagSplit = 0x01;
    public const ushort FlagObfuscated = 0x02;
    public const ushort FlagCompressed = 0x04;
    public const ushort FlagInvalid = 0x08;

    public const int MinHeaderLength = 0x240;
    public const int MaxHeaderLength = 16 * 1024 * 1024;
    public const int MinVolumeHeaderLength = 0x54;
    public const int MaxDirectoryCount = 16_384;
    public const int MaxFileCount = 65_536;
    public const int MaxGroupCount = 1_024;
    public const int MaxComponentCount = 1_024;
    public const int MaxVolumeCount = 256;
    public const int MaxChainNodes = 4_096;
    public const int MaxLinkHops = 64;
    public const long MaxExpandedFileBytes = 2L * 1024 * 1024 * 1024;
    public const int MaxDeflateBlockExpandedBytes = 256 * 1024;

    private const int HashBucketCount = 71;
    private const int GroupBucketsOffset = 0x3E;
    private const int ComponentBucketsOffset = GroupBucketsOffset + HashBucketCount * 4;
    private const int MinCabDescriptorSize = ComponentBucketsOffset + HashBucketCount * 4;
    private const int FileDescriptorSize = 0x57;
    private const int GroupRecordMinSize = 30;
    private const int CopyBufferSize = 64 * 1024;

    private static readonly HashSet<string> ExcludedExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".sys", ".bat", ".cmd", ".ps1", ".psm1", ".psd1",
        ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".msp",
        ".scr", ".cpl", ".lnk", ".url", ".reg", ".cab", ".hdr", ".ex_", ".inx"
    };

    private static readonly Dictionary<string, RuntimeMediaGroupMapping> RuntimeGroupMap =
        new RuntimeMediaGroupMapping[]
        {
            new("GameData_ALL_Recursive", "GameData", Required: true, Category: "Base"),
            new("GameData_ALL_Ranger", "GameData", Required: true, Category: "Base"),
            new("UIGraphics", "UIGraphics", Required: true, Category: "Base"),
            new("Downloads", "Downloads", Required: true, Category: "Base"),
            new("UserData", "UserData", Required: true, Category: "Base"),
            new("UserData2", "UserData2", Required: true, Category: "Base"),
            new("TemplateUserData", "TemplateUserData", Required: true, Category: "Base"),
            new("TemplateNPCs", "TemplateNPCs", Required: true, Category: "Base"),
            new("SoundData_SimsSounds", "SoundData", Required: false, Category: "Sound"),
            new("Music_ALL_Recursive", "Music", Required: false, Category: "Music"),
            new("ExpansionShared", "ExpansionShared", Required: false, Category: "ExpansionShared"),
            new("ExpansionPack1", "ExpansionPack", Required: false, Category: "Expansion1"),
            new("ExpansionPack2", "ExpansionPack2", Required: false, Category: "Expansion2"),
            new("ExpansionPack3", "ExpansionPack3", Required: false, Category: "Expansion3"),
            new("ExpansionPack4", "ExpansionPack4", Required: false, Category: "Expansion4"),
            new("ExpansionPack5", "ExpansionPack5", Required: false, Category: "Expansion5"),
            new("ExpansionPack6", "ExpansionPack6", Required: false, Category: "Expansion6"),
            new("ExpansionPack7", "ExpansionPack7", Required: false, Category: "Expansion7"),
            new("ExpansionPackGOLD", "Deluxe", Required: false, Category: "Deluxe"),
            new("TemplateDowntown", "TemplateDowntown", Required: false, Category: "Expansion3"),
            new("TemplateMagicTown", "TemplateMagictown", Required: false, Category: "Expansion7"),
            new("TemplateStudiotown", "TemplateStudiotown", Required: false, Category: "Expansion6"),
            new("TemplateVacation", "TemplateVacation", Required: false, Category: "Expansion4"),
            new("TemplateCommunity", "TemplateCommunity", Required: false, Category: "Expansion5"),
            new("TemplateFamilyUnleashed", "TemplateFamilyUnleashed", Required: false, Category: "Expansion5")
        }.ToDictionary(x => x.GroupName, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, RuntimeMediaGroupMapping> RuntimeGroups => RuntimeGroupMap;

    public static IReadOnlySet<string> ExcludedExtensions => ExcludedExtensionSet;

    public static bool TryGetRuntimeGroup(string groupName, out RuntimeMediaGroupMapping? mapping) =>
        RuntimeGroupMap.TryGetValue(groupName, out mapping);

    public static bool IsExcludedExtension(string fileNameOrPath)
    {
        if (string.IsNullOrEmpty(fileNameOrPath))
            return false;

        var ext = Path.GetExtension(fileNameOrPath);
        return !string.IsNullOrEmpty(ext) && ExcludedExtensionSet.Contains(ext);
    }

    public static bool IsWebTemplateEntry(InstallShieldFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.GroupName.StartsWith("UserData_WT_", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.Equals(entry.GroupName, "UserData", StringComparison.OrdinalIgnoreCase))
            return false;

        var rel = entry.GroupRelativePath.Replace('\\', '/').TrimStart('/');
        return rel.Equals("Web Templates", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("Web Templates/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsExcludedFromRuntimeImport(InstallShieldFileEntry entry, bool includeWebTemplates = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.IsInvalid
            || entry.IsExternal
            || !RuntimeGroupMap.ContainsKey(entry.GroupName)
            || (!includeWebTemplates && IsWebTemplateEntry(entry))
            || IsExcludedExtension(entry.FileName);
    }

    public static bool TryResolveRuntimeTargetPath(
        InstallShieldFileEntry entry,
        out string targetPath,
        out string? skipReason,
        bool includeWebTemplates = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        targetPath = string.Empty;

        if (entry.IsInvalid)
        {
            skipReason = "invalid";
            return false;
        }
        if (entry.IsExternal)
        {
            skipReason = "external";
            return false;
        }
        if (!RuntimeGroupMap.TryGetValue(entry.GroupName, out var mapping))
        {
            skipReason = "excluded-group";
            return false;
        }
        if (!includeWebTemplates && IsWebTemplateEntry(entry))
        {
            skipReason = "web-template";
            return false;
        }
        if (IsExcludedExtension(entry.FileName))
        {
            skipReason = "excluded-extension";
            return false;
        }

        var rel = entry.GroupRelativePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(rel))
            throw new InvalidDataException($"Caminho relativo vazio para entrada #{entry.Index} do grupo {entry.GroupName}.");

        targetPath = ContentPath.Normalize($"{mapping.TargetDirectory}/{rel}");
        skipReason = null;
        return true;
    }

    public static InstallShieldCabinetInfo Inspect(IMediaVolumeProvider provider, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        cancellation.ThrowIfCancellationRequested();

        byte[] hdr = ReadHeaderBytes(provider);

        uint signature = ReadUInt32(hdr, 0);
        uint version = ReadUInt32(hdr, 4);
        if (signature != ExpectedSignature)
            throw new InvalidDataException($"Assinatura invalida em data1.hdr: 0x{signature:X8} (esperado 0x{ExpectedSignature:X8}).");
        if (version != ExpectedVersion)
            throw new InvalidDataException($"Versao de cabinet nao suportada em data1.hdr: 0x{version:X8} (esperado 0x{ExpectedVersion:X8}).");

        uint cabDescriptorOffset = ReadUInt32(hdr, 12);
        uint cabDescriptorSize = ReadUInt32(hdr, 16);
        if (cabDescriptorSize < MinCabDescriptorSize
            || (ulong)cabDescriptorOffset + cabDescriptorSize > (ulong)hdr.Length)
        {
            throw new InvalidDataException(
                $"Descritor do cabinet fora dos limites de data1.hdr (offset=0x{cabDescriptorOffset:X}, tamanho=0x{cabDescriptorSize:X}, arquivo={hdr.Length}).");
        }

        int cd = checked((int)cabDescriptorOffset);
        uint fileTableOffset = ReadUInt32(hdr, cd + 0x0C);
        uint fileTableSize = ReadUInt32(hdr, cd + 0x14);
        uint directoryCount = ReadUInt32(hdr, cd + 0x1C);
        uint fileCount = ReadUInt32(hdr, cd + 0x28);
        uint fileDescriptorOffset = ReadUInt32(hdr, cd + 0x2C);

        if (directoryCount > MaxDirectoryCount)
            throw new InvalidDataException($"Contagem de diretorios excede limite seguro em data1.hdr: {directoryCount} (max {MaxDirectoryCount}).");
        if (fileCount > MaxFileCount)
            throw new InvalidDataException($"Contagem de arquivos excede limite seguro em data1.hdr: {fileCount} (max {MaxFileCount}).");

        ulong ftStart = (ulong)cd + fileTableOffset;
        if (ftStart >= (ulong)hdr.Length || ftStart + fileTableSize > (ulong)hdr.Length)
            throw new InvalidDataException($"Tabela de arquivos fora dos limites de data1.hdr (offset=0x{ftStart:X}, tamanho=0x{fileTableSize:X}).");

        if (ftStart + (ulong)directoryCount * 4UL > (ulong)hdr.Length)
            throw new InvalidDataException("Tabela de diretorios truncada em data1.hdr.");

        ulong descriptorsStart = ftStart + fileDescriptorOffset;
        if (descriptorsStart + (ulong)fileCount * FileDescriptorSize > (ulong)hdr.Length)
            throw new InvalidDataException("Tabela de descritores de arquivo truncada em data1.hdr.");

        var directories = new string[directoryCount];
        for (int i = 0; i < directories.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            uint dirNameOff = ReadUInt32(hdr, checked((int)(ftStart + (ulong)i * 4UL)));
            directories[i] = ReadLatin1CString(hdr, ftStart + dirNameOff, "data1.hdr");
        }

        var groups = ParseGroups(hdr, cd, fileCount, cancellation);
        var groupNameSet = new HashSet<string>(groups.Select(g => g.Name), StringComparer.Ordinal);
        var components = ParseComponents(hdr, cd, cabDescriptorSize, groupNameSet, cancellation);

        var fileGroupNames = new string[fileCount];
        Array.Fill(fileGroupNames, string.Empty);
        foreach (var group in groups)
        {
            if (group.FileCount <= 0)
                continue;
            for (uint idx = group.FirstFileIndex; idx <= group.LastFileIndex; idx++)
                fileGroupNames[idx] = group.Name;
        }

        var rawFiles = new RawFileDescriptor[fileCount];
        int maxVolume = 1;
        for (int i = 0; i < rawFiles.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            int o = checked((int)(descriptorsStart + (ulong)i * FileDescriptorSize));

            ushort flags = ReadUInt16(hdr, o);
            ulong expandedRaw = ReadUInt64(hdr, o + 2);
            ulong compressedRaw = ReadUInt64(hdr, o + 10);
            ulong dataOffsetRaw = ReadUInt64(hdr, o + 18);
            string md5Hex = Convert.ToHexStringLower(hdr.AsSpan(o + 26, 16));
            uint nameOffset = ReadUInt32(hdr, o + 58);
            ushort directoryIndex = ReadUInt16(hdr, o + 62);
            ushort dosDate = ReadUInt16(hdr, o + 68);
            ushort dosTime = ReadUInt16(hdr, o + 70);
            uint linkPrev = ReadUInt32(hdr, o + 76);
            uint linkNext = ReadUInt32(hdr, o + 80);
            byte linkFlags = hdr[o + 84];
            ushort volume = ReadUInt16(hdr, o + 85);

            bool isInvalid = (flags & FlagInvalid) != 0;
            if (!isInvalid)
            {
                if ((flags & FlagObfuscated) != 0)
                    throw new InvalidDataException($"Arquivo ofuscado (flag 0x02) nao suportado no indice {i} em data1.hdr.");
                if (expandedRaw > (ulong)MaxExpandedFileBytes)
                    throw new InvalidDataException($"Tamanho expandido excede o limite seguro ({MaxExpandedFileBytes} bytes) no arquivo #{i}: {expandedRaw} bytes.");
                if (directoryIndex >= directoryCount)
                    throw new InvalidDataException($"Indice de diretorio fora da faixa ({directoryIndex} >= {directoryCount}) no arquivo #{i} em data1.hdr.");
                if (volume == 0 || volume > MaxVolumeCount)
                    throw new InvalidDataException($"Numero de volume invalido ({volume}) no arquivo #{i} em data1.hdr.");
                if (volume > maxVolume)
                    maxVolume = volume;
            }

            long expandedLength = ToCheckedInt64(expandedRaw, $"ExpandedLength do arquivo #{i}");
            long compressedLength = ToCheckedInt64(compressedRaw, $"CompressedLength do arquivo #{i}");
            long dataOffset = ToCheckedInt64(dataOffsetRaw, $"DataOffset do arquivo #{i}");

            string dirName = directoryIndex < directoryCount ? directories[directoryIndex] : string.Empty;
            string fileName;
            if (!isInvalid)
            {
                fileName = ReadLatin1CString(hdr, ftStart + nameOffset, "data1.hdr");
            }
            else if (!TryReadLatin1CString(hdr, ftStart + nameOffset, out fileName))
            {
                fileName = string.Empty;
            }

            string groupRelativePath = dirName.Length > 0 ? $"{dirName}\\{fileName}" : $"\\{fileName}";

            rawFiles[i] = new RawFileDescriptor(
                Index: i,
                GroupName: fileGroupNames[i],
                DirectoryName: dirName,
                FileName: fileName,
                GroupRelativePath: groupRelativePath,
                Flags: flags,
                ExpandedLength: expandedLength,
                CompressedLength: compressedLength,
                DataOffset: dataOffset,
                DescriptorMd5: md5Hex,
                DirectoryIndex: directoryIndex,
                DosDate: dosDate,
                DosTime: dosTime,
                LinkPrev: linkPrev,
                LinkNext: linkNext,
                LinkFlags: linkFlags,
                Volume: volume,
                IsInvalid: isInvalid);
        }

        var headIndices = new int[rawFiles.Length];
        for (int i = 0; i < rawFiles.Length; i++)
        {
            var raw = rawFiles[i];
            bool hasLinkPrev = !raw.IsInvalid && (raw.LinkFlags & 0x01) != 0;
            headIndices[i] = hasLinkPrev ? ResolveLinkHead(rawFiles, i) : i;
        }

        var volumeMap = new Dictionary<int, InstallShieldVolumeInfo>(maxVolume);
        for (int v = 1; v <= maxVolume; v++)
        {
            cancellation.ThrowIfCancellationRequested();
            var vol = ReadVolumeHeader(provider, v);
            volumeMap[v] = vol;

            // Valida imediatamente entradas inteiras deste volume antes de abrir o volume seguinte.
            for (int i = 0; i < rawFiles.Length; i++)
            {
                var raw = rawFiles[i];
                if (raw.Volume != v || raw.IsInvalid || headIndices[i] != i)
                    continue;

                bool rawCompressed = (raw.Flags & FlagCompressed) != 0;
                bool rawExternal = !rawCompressed && raw.ExpandedLength > 0 && raw.DataOffset < vol.DataOffset;
                if (rawExternal)
                    continue;

                if (raw.CompressedLength == 0)
                {
                    if (!rawCompressed && raw.ExpandedLength != 0)
                        throw new InvalidDataException($"Tamanho inconsistente em entrada nao comprimida #{raw.Index} ({raw.GroupName}:{raw.GroupRelativePath}).");
                    continue;
                }

                if ((raw.Flags & FlagSplit) == 0)
                {
                    if (raw.DataOffset < vol.DataOffset
                        || raw.DataOffset > vol.Length
                        || raw.CompressedLength > vol.Length - raw.DataOffset)
                    {
                        throw new InvalidDataException(
                            $"Volume truncado: data{v}.cab nao contem os {raw.CompressedLength} bytes comprimidos no offset 0x{raw.DataOffset:X} para #{raw.Index} ({raw.GroupName}:{raw.GroupRelativePath}); tamanho atual {vol.Length} bytes.");
                    }
                }
            }
        }

        var files = new InstallShieldFileEntry[fileCount];
        int splitCount = 0;
        int linkCount = 0;
        int externalCount = 0;
        int invalidCount = 0;
        long totalExpandedBytes = 0;
        long totalCompressedBytes = 0;

        for (int i = 0; i < rawFiles.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var raw = rawFiles[i];
            int headIndex = headIndices[i];
            bool hasLinkPrev = headIndex != i;
            var headRaw = rawFiles[headIndex];

            bool isLink = hasLinkPrev
                && (raw.Volume != headRaw.Volume
                    || raw.DataOffset != headRaw.DataOffset
                    || raw.CompressedLength != headRaw.CompressedLength);

            bool isExternal = !raw.IsInvalid
                && !hasLinkPrev
                && (raw.Flags & FlagCompressed) == 0
                && raw.ExpandedLength > 0
                && raw.DataOffset < volumeMap[raw.Volume].DataOffset;

            bool isSplit = !raw.IsInvalid && !hasLinkPrev && (raw.Flags & FlagSplit) != 0;

            var entry = new InstallShieldFileEntry(
                Index: raw.Index,
                GroupName: raw.GroupName,
                DirectoryName: raw.DirectoryName,
                FileName: raw.FileName,
                GroupRelativePath: raw.GroupRelativePath,
                Flags: raw.Flags,
                ExpandedLength: raw.ExpandedLength,
                CompressedLength: raw.CompressedLength,
                DataOffset: raw.DataOffset,
                DescriptorMd5: raw.DescriptorMd5,
                DirectoryIndex: raw.DirectoryIndex,
                DosDate: raw.DosDate,
                DosTime: raw.DosTime,
                LinkPrev: raw.LinkPrev,
                LinkNext: raw.LinkNext,
                LinkFlags: raw.LinkFlags,
                Volume: raw.Volume,
                HeadIndex: headIndex,
                IsInvalid: raw.IsInvalid,
                IsLink: isLink,
                IsExternal: isExternal,
                IsSplit: isSplit);

            files[i] = entry;

            if (entry.IsInvalid) invalidCount++;
            if (entry.IsLink) linkCount++;
            if (entry.IsExternal) externalCount++;
            if (entry.IsSplit) splitCount++;

            checked
            {
                totalExpandedBytes += entry.ExpandedLength;
                totalCompressedBytes += entry.CompressedLength;
            }
        }

        // Valida cobertura multi-volume para entradas divididas entre volumes.
        for (int i = 0; i < files.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = files[i];
            if (!entry.IsSplit || entry.CompressedLength == 0)
                continue;

            long remaining = entry.CompressedLength;
            int v = entry.Volume;
            bool first = true;
            while (remaining > 0)
            {
                if (!volumeMap.TryGetValue(v, out var vol))
                {
                    vol = ReadVolumeHeader(provider, v);
                    volumeMap[v] = vol;
                }

                long startOffset = first ? entry.DataOffset : vol.DataOffset;
                if (startOffset < vol.DataOffset || startOffset >= vol.Length)
                {
                    throw new InvalidDataException(
                        $"Volume truncado: data{v}.cab nao contem dados no offset 0x{startOffset:X} para o arquivo dividido #{entry.Index} ({entry.GroupName}:{entry.GroupRelativePath}); tamanho atual {vol.Length} bytes.");
                }

                long available = vol.Length - startOffset;
                long take = Math.Min(remaining, available);
                remaining -= take;
                first = false;
                if (remaining > 0)
                    v++;
            }
        }

        var orderedVolumes = volumeMap.Values.OrderBy(v => v.VolumeNumber).ToArray();

        return new InstallShieldCabinetInfo(
            SourceDescription: provider.SourceDescription,
            Signature: signature,
            Version: version,
            VersionHex: $"0x{version:X8}",
            DirectoryCount: directories.Length,
            FileCount: files.Length,
            GroupCount: groups.Length,
            ComponentCount: components.Length,
            SplitFileCount: splitCount,
            LinkFileCount: linkCount,
            ExternalFileCount: externalCount,
            InvalidFileCount: invalidCount,
            TotalExpandedBytes: totalExpandedBytes,
            TotalCompressedBytes: totalCompressedBytes,
            Directories: directories,
            Volumes: orderedVolumes,
            Groups: groups,
            Components: components,
            Files: files);
    }

    public static InstallShieldStreamResult StreamEntry(
        IMediaVolumeProvider provider,
        InstallShieldCabinetInfo cabinet,
        InstallShieldFileEntry entry,
        Stream? destination = null,
        bool computeSha256 = false,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cabinet);
        ArgumentNullException.ThrowIfNull(entry);

        var volumeMap = cabinet.Volumes.ToDictionary(v => v.VolumeNumber);
        var buffers = new ExtractionBuffers();
        using var volumeCache = new VolumeStreamCache(provider);
        return StreamEntryCore(volumeCache, volumeMap, cabinet, entry, destination, computeSha256, buffers, throwOnMd5Mismatch: true, out _, cancellation);
    }

    public static IReadOnlyList<ContentEntry> ExtractEntries(
        IMediaVolumeProvider provider,
        InstallShieldCabinetInfo cabinet,
        IReadOnlyList<(InstallShieldFileEntry Entry, string TargetPath)> plannedEntries,
        string destinationDataRoot,
        CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cabinet);
        ArgumentNullException.ThrowIfNull(plannedEntries);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDataRoot);

        var volumeMap = cabinet.Volumes.ToDictionary(v => v.VolumeNumber);
        var buffers = new ExtractionBuffers();
        var extracted = new List<ContentEntry>(plannedEntries.Count);
        long totalWrittenBytes = 0;

        using var volumeCache = new VolumeStreamCache(provider);

        foreach (var (entry, targetPath) in plannedEntries)
        {
            cancellation.ThrowIfCancellationRequested();
            var fullDest = LocalPaths.Resolve(destinationDataRoot, targetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);

            using var output = new FileStream(fullDest, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize);
            var streamRes = StreamEntryCore(
                volumeCache,
                volumeMap,
                cabinet,
                entry,
                output,
                computeSha256: true,
                buffers,
                throwOnMd5Mismatch: true,
                out _,
                cancellation);
            output.Flush();

            if (streamRes.Sha256 is null)
                throw new InvalidOperationException($"SHA-256 nao calculado para {targetPath}.");

            checked { totalWrittenBytes += streamRes.ExpandedBytes; }
            extracted.Add(new ContentEntry(targetPath, streamRes.ExpandedBytes, streamRes.Sha256));
            progress?.Invoke(new ImportProgress("extract-media", targetPath, totalWrittenBytes));
        }

        return extracted;
    }

    public static InstallShieldVerificationReport VerifyAllEntries(
        IMediaVolumeProvider provider,
        InstallShieldCabinetInfo cabinet,
        bool computeSha256 = false,
        Func<InstallShieldFileEntry, Stream?>? openDestination = null,
        bool throwOnMd5Mismatch = false,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cabinet);

        var volumeMap = cabinet.Volumes.ToDictionary(v => v.VolumeNumber);
        var buffers = new ExtractionBuffers();
        var verified = new List<InstallShieldStreamResult>(cabinet.Files.Count);
        var failures = new List<InstallShieldVerificationFailure>();
        int skippedExternal = 0;
        int skippedInvalid = 0;
        int md5Mismatch = 0;
        long verifiedExpandedBytes = 0;

        using var volumeCache = new VolumeStreamCache(provider);

        foreach (var entry in cabinet.Files)
        {
            cancellation.ThrowIfCancellationRequested();

            if (entry.IsInvalid)
            {
                skippedInvalid++;
                continue;
            }

            if (entry.IsExternal)
            {
                skippedExternal++;
                continue;
            }

            using var destination = openDestination?.Invoke(entry);
            var result = StreamEntryCore(volumeCache, volumeMap, cabinet, entry, destination, computeSha256, buffers, throwOnMd5Mismatch, out var md5Error, cancellation);
            if (md5Error != null)
            {
                md5Mismatch++;
                failures.Add(new InstallShieldVerificationFailure(entry.Index, entry.GroupName, entry.GroupRelativePath, md5Error));
                continue;
            }

            verified.Add(result);
            checked { verifiedExpandedBytes += result.ExpandedBytes; }
        }

        return new InstallShieldVerificationReport(
            TotalEntries: cabinet.Files.Count,
            VerifiedMd5Count: verified.Count,
            Md5MismatchCount: md5Mismatch,
            SkippedExternalCount: skippedExternal,
            SkippedInvalidCount: skippedInvalid,
            VerifiedExpandedBytes: verifiedExpandedBytes,
            VerifiedEntries: verified,
            Failures: failures);
    }

    private static InstallShieldStreamResult StreamEntryCore(
        VolumeStreamCache volumeCache,
        IReadOnlyDictionary<int, InstallShieldVolumeInfo> volumeMap,
        InstallShieldCabinetInfo cabinet,
        InstallShieldFileEntry entry,
        Stream? destination,
        bool computeSha256,
        ExtractionBuffers buffers,
        bool throwOnMd5Mismatch,
        out string? md5MismatchError,
        CancellationToken cancellation)
    {
        md5MismatchError = null;
        string entryLabel = $"#{entry.Index} {entry.GroupName}:{entry.GroupRelativePath}";
        if (entry.IsInvalid)
            throw new InvalidDataException($"Entrada invalida nao pode ser extraida: {entryLabel}.");
        if (entry.IsExternal)
            throw new InvalidDataException($"Entrada externa nao esta contida nos volumes .cab: {entryLabel}.");

        if (entry.HeadIndex < 0 || entry.HeadIndex >= cabinet.Files.Count)
            throw new InvalidDataException($"Indice head fora da faixa ({entry.HeadIndex}) para {entryLabel}.");

        var head = cabinet.Files[entry.HeadIndex];
        if (head.IsInvalid || head.IsExternal)
            throw new InvalidDataException($"Entrada head #{head.Index} invalida ou externa para {entryLabel}.");
        if ((head.Flags & FlagObfuscated) != 0)
            throw new InvalidDataException($"Entrada ofuscada (flag 0x02) nao suportada para {entryLabel}.");
        if (head.ExpandedLength > MaxExpandedFileBytes)
            throw new InvalidDataException($"Tamanho expandido excede limite seguro para {entryLabel}.");

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha256 = computeSha256 ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

        long totalExpanded = 0;

        if (head.CompressedLength == 0 && head.ExpandedLength == 0)
        {
            // Entrada vazia (0 bytes): nao precisa abrir volume.
        }
        else if (!head.IsCompressed)
        {
            if (head.CompressedLength != head.ExpandedLength)
            {
                throw new InvalidDataException(
                    $"Tamanho comprimido ({head.CompressedLength}) difere do expandido ({head.ExpandedLength}) em entrada sem compressao {entryLabel}.");
            }

            using var rawStream = new MultiVolumeReadStream(volumeCache, volumeMap, head.Volume, head.DataOffset, head.CompressedLength, entryLabel);
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                int read = rawStream.Read(buffers.OutBuffer, 0, buffers.OutBuffer.Length);
                if (read == 0)
                    break;
                totalExpanded += read;
                if (totalExpanded > head.ExpandedLength)
                    throw new InvalidDataException($"Leitura excedeu tamanho esperado ({head.ExpandedLength} bytes) em data{rawStream.CurrentVolume}.cab para {entryLabel}.");
                md5.AppendData(buffers.OutBuffer, 0, read);
                sha256?.AppendData(buffers.OutBuffer, 0, read);
                destination?.Write(buffers.OutBuffer, 0, read);
            }
        }
        else
        {
            using var rawStream = new MultiVolumeReadStream(volumeCache, volumeMap, head.Volume, head.DataOffset, head.CompressedLength, entryLabel);
            long remainingComp = head.CompressedLength;

            while (remainingComp > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if (remainingComp < 2)
                {
                    throw new InvalidDataException(
                        $"Cabecalho de bloco truncado ({remainingComp} byte restante) em data{rawStream.CurrentVolume}.cab para {entryLabel}.");
                }

                ReadExactlyOrThrow(rawStream, buffers.LenBuffer.AsSpan(0, 2), entryLabel);
                remainingComp -= 2;

                ushort blockCompLen = BinaryPrimitives.ReadUInt16LittleEndian(buffers.LenBuffer);
                if (blockCompLen == 0 || blockCompLen > remainingComp)
                {
                    throw new InvalidDataException(
                        $"Tamanho de bloco comprimido invalido ({blockCompLen} bytes, restando {remainingComp}) em data{rawStream.CurrentVolume}.cab para {entryLabel}.");
                }

                ReadExactlyOrThrow(rawStream, buffers.CompBuffer.AsSpan(0, blockCompLen), entryLabel);
                remainingComp -= blockCompLen;

                int blockExpanded = 0;
                try
                {
                    using var ms = new MemoryStream(buffers.CompBuffer, 0, blockCompLen, writable: false);
                    using var deflate = new DeflateStream(ms, CompressionMode.Decompress, leaveOpen: true);
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int read = deflate.Read(buffers.OutBuffer, 0, buffers.OutBuffer.Length);
                        if (read == 0)
                            break;

                        blockExpanded += read;
                        if (blockExpanded > MaxDeflateBlockExpandedBytes)
                        {
                            throw new InvalidDataException(
                                $"Bloco DEFLATE excede o limite seguro ({MaxDeflateBlockExpandedBytes} bytes) em data{rawStream.CurrentVolume}.cab para {entryLabel}.");
                        }

                        totalExpanded += read;
                        if (totalExpanded > head.ExpandedLength)
                        {
                            throw new InvalidDataException(
                                $"Tamanho expandido excede o descritor ({head.ExpandedLength} bytes) em data{rawStream.CurrentVolume}.cab para {entryLabel}.");
                        }

                        md5.AppendData(buffers.OutBuffer, 0, read);
                        sha256?.AppendData(buffers.OutBuffer, 0, read);
                        destination?.Write(buffers.OutBuffer, 0, read);
                    }
                }
                catch (InvalidDataException ex)
                {
                    if (ex.Message.Contains(entryLabel, StringComparison.Ordinal))
                        throw;
                    throw new InvalidDataException(
                        $"Dados DEFLATE corrompidos em data{rawStream.CurrentVolume}.cab para {entryLabel}: {ex.Message}", ex);
                }
            }
        }

        if (totalExpanded != head.ExpandedLength || totalExpanded != entry.ExpandedLength)
        {
            throw new InvalidDataException(
                $"Tamanho expandido divergente para {entryLabel}: esperado {entry.ExpandedLength} (head {head.ExpandedLength}), obtido {totalExpanded}.");
        }

        string md5Hex = Convert.ToHexStringLower(md5.GetHashAndReset());
        if (!string.Equals(md5Hex, entry.DescriptorMd5, StringComparison.OrdinalIgnoreCase))
        {
            string message = $"MD5 divergente para {entryLabel}: esperado {entry.DescriptorMd5}, calculado {md5Hex}.";
            if (throwOnMd5Mismatch)
                throw new InvalidDataException(message);
            md5MismatchError = message;
        }

        string? sha256Hex = sha256 != null ? Convert.ToHexStringLower(sha256.GetHashAndReset()) : null;
        return new InstallShieldStreamResult(entry.Index, totalExpanded, md5Hex, sha256Hex);
    }

    private static byte[] ReadHeaderBytes(IMediaVolumeProvider provider)
    {
        using var stream = provider.OpenHeader();
        if (!stream.CanRead || !stream.CanSeek)
            throw new InvalidDataException("Stream de data1.hdr precisa suportar leitura e busca aleatoria.");

        if (stream.Length < MinHeaderLength)
            throw new InvalidDataException($"Cabecalho truncado em data1.hdr ({stream.Length} bytes, minimo {MinHeaderLength}).");
        if (stream.Length > MaxHeaderLength)
            throw new InvalidDataException($"Cabecalho excede o limite seguro em data1.hdr ({stream.Length} bytes, maximo {MaxHeaderLength}).");

        var buffer = new byte[(int)stream.Length];
        stream.Position = 0;
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static InstallShieldVolumeInfo ReadVolumeHeader(IMediaVolumeProvider provider, int volumeNumber)
    {
        if (!provider.VolumeExists(volumeNumber))
            throw new InvalidDataException($"Volume ausente: data{volumeNumber}.cab.");

        long length = provider.GetVolumeLength(volumeNumber);
        if (length < MinVolumeHeaderLength)
            throw new InvalidDataException($"Volume truncado: data{volumeNumber}.cab ({length} bytes).");

        using var stream = provider.OpenVolume(volumeNumber);
        if (!stream.CanRead || !stream.CanSeek)
            throw new InvalidDataException($"Stream de data{volumeNumber}.cab precisa suportar leitura e busca aleatoria.");

        Span<byte> header = stackalloc byte[MinVolumeHeaderLength];
        stream.Position = 0;
        stream.ReadExactly(header);

        uint signature = BinaryPrimitives.ReadUInt32LittleEndian(header[0..4]);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
        if (signature != ExpectedSignature)
            throw new InvalidDataException($"Assinatura invalida em data{volumeNumber}.cab: 0x{signature:X8} (esperado 0x{ExpectedSignature:X8}).");
        if (version != ExpectedVersion)
            throw new InvalidDataException($"Versao de cabinet nao suportada em data{volumeNumber}.cab: 0x{version:X8} (esperado 0x{ExpectedVersion:X8}).");

        uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[20..24]);
        uint firstFileIndex = BinaryPrimitives.ReadUInt32LittleEndian(header[28..32]);
        uint lastFileIndex = BinaryPrimitives.ReadUInt32LittleEndian(header[32..36]);

        if (dataOffset < MinVolumeHeaderLength || dataOffset > length)
        {
            throw new InvalidDataException(
                $"Offset de dados invalido ou volume truncado em data{volumeNumber}.cab (dataOffset=0x{dataOffset:X}, tamanho={length} bytes).");
        }

        return new InstallShieldVolumeInfo(volumeNumber, length, dataOffset, firstFileIndex, lastFileIndex);
    }

    private static InstallShieldGroupInfo[] ParseGroups(byte[] hdr, int cd, uint fileCount, CancellationToken cancellation)
    {
        var groups = new List<InstallShieldGroupInfo>();
        var visited = new HashSet<uint>();
        int nodesVisited = 0;

        for (int b = 0; b < HashBucketCount; b++)
        {
            uint p = ReadUInt32(hdr, cd + GroupBucketsOffset + 4 * b);
            while (p != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++nodesVisited > MaxChainNodes || !visited.Add(p))
                    throw new InvalidDataException("Lista encadeada de grupos invalida ou ciclica em data1.hdr.");
                if (groups.Count >= MaxGroupCount)
                    throw new InvalidDataException($"Contagem de grupos excede o limite seguro ({MaxGroupCount}) em data1.hdr.");
                if ((ulong)cd + p + 12UL > (ulong)hdr.Length)
                    throw new InvalidDataException("No de grupo fora dos limites em data1.hdr.");

                int nodeOff = cd + checked((int)p);
                uint nameOff = ReadUInt32(hdr, nodeOff);
                uint descOff = ReadUInt32(hdr, nodeOff + 4);
                uint nextOff = ReadUInt32(hdr, nodeOff + 8);

                string name = ReadLatin1CString(hdr, (ulong)cd + nameOff, "data1.hdr");
                if ((ulong)cd + descOff + GroupRecordMinSize > (ulong)hdr.Length)
                    throw new InvalidDataException($"Registro do grupo '{name}' fora dos limites em data1.hdr.");

                int r = cd + checked((int)descOff);
                long expandedBytes = ToCheckedInt64(ReadUInt64(hdr, r + 4), $"ExpandedBytes do grupo '{name}'");
                long compressedBytes = ToCheckedInt64(ReadUInt64(hdr, r + 12), $"CompressedBytes do grupo '{name}'");
                ushort attributes = ReadUInt16(hdr, r + 20);
                uint firstFile = ReadUInt32(hdr, r + 22);
                uint lastFile = ReadUInt32(hdr, r + 26);

                int count = 0;
                if (firstFile != uint.MaxValue && lastFile != uint.MaxValue && firstFile <= lastFile)
                {
                    if (lastFile >= fileCount)
                    {
                        throw new InvalidDataException(
                            $"Faixa de arquivos invalida no grupo '{name}' em data1.hdr: {firstFile}..{lastFile} (total {fileCount}).");
                    }

                    count = checked((int)(lastFile - firstFile + 1));
                }

                groups.Add(new InstallShieldGroupInfo(name, expandedBytes, compressedBytes, attributes, firstFile, lastFile, count));
                p = nextOff;
            }
        }

        return groups
            .OrderBy(g => g.FirstFileIndex)
            .ThenBy(g => g.LastFileIndex)
            .ThenBy(g => g.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static InstallShieldComponentInfo[] ParseComponents(
        byte[] hdr,
        int cd,
        uint cabDescriptorSize,
        HashSet<string> knownGroupNames,
        CancellationToken cancellation)
    {
        var components = new List<InstallShieldComponentInfo>();
        var visited = new HashSet<uint>();
        int nodesVisited = 0;

        for (int b = 0; b < HashBucketCount; b++)
        {
            uint p = ReadUInt32(hdr, cd + ComponentBucketsOffset + 4 * b);
            while (p != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++nodesVisited > MaxChainNodes || !visited.Add(p))
                    throw new InvalidDataException("Lista encadeada de componentes invalida ou ciclica em data1.hdr.");
                if (components.Count >= MaxComponentCount)
                    throw new InvalidDataException($"Contagem de componentes excede o limite seguro ({MaxComponentCount}) em data1.hdr.");
                if ((ulong)cd + p + 12UL > (ulong)hdr.Length)
                    throw new InvalidDataException("No de componente fora dos limites em data1.hdr.");

                int nodeOff = cd + checked((int)p);
                uint nameOff = ReadUInt32(hdr, nodeOff);
                uint descOff = ReadUInt32(hdr, nodeOff + 4);
                uint nextOff = ReadUInt32(hdr, nodeOff + 8);

                string name = ReadLatin1CString(hdr, (ulong)cd + nameOff, "data1.hdr");
                string[] groupNames = ExtractComponentGroups(hdr, cd, cabDescriptorSize, descOff, knownGroupNames);
                components.Add(new InstallShieldComponentInfo(name, groupNames));
                p = nextOff;
            }
        }

        return components
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static string[] ExtractComponentGroups(
        byte[] hdr,
        int cd,
        uint cabDescriptorSize,
        uint descOff,
        HashSet<string> knownGroupNames)
    {
        ulong recBase = (ulong)cd + descOff;
        for (int k = 0x30; k < 0x90; k++)
        {
            ulong fieldOff = recBase + (ulong)k;
            if (fieldOff + 6UL > (ulong)hdr.Length)
                break;

            int pos = checked((int)fieldOff);
            ushort count = ReadUInt16(hdr, pos);
            uint tableOff = ReadUInt32(hdr, pos + 2);

            if (count == 0 || count >= 80 || tableOff == 0)
                continue;

            ulong tableBytes = (ulong)count * 4UL;
            if ((ulong)tableOff + tableBytes > cabDescriptorSize)
                continue;

            ulong absTable = (ulong)cd + tableOff;
            if (absTable + tableBytes > (ulong)hdr.Length)
                continue;

            var matched = new string[count];
            bool allValid = true;
            for (int j = 0; j < count; j++)
            {
                uint gNameOff = ReadUInt32(hdr, checked((int)(absTable + (ulong)j * 4UL)));
                if (!TryReadLatin1CString(hdr, (ulong)cd + gNameOff, out var gName) || !knownGroupNames.Contains(gName))
                {
                    allValid = false;
                    break;
                }

                matched[j] = gName;
            }

            if (allValid)
                return matched;
        }

        return [];
    }

    private static int ResolveLinkHead(RawFileDescriptor[] rawFiles, int startIndex)
    {
        int current = startIndex;
        int hops = 0;
        var seen = new HashSet<int> { current };

        while ((rawFiles[current].LinkFlags & 0x01) != 0)
        {
            if (++hops > MaxLinkHops)
            {
                var start = rawFiles[startIndex];
                throw new InvalidDataException(
                    $"Cadeia de links excede {MaxLinkHops} saltos no arquivo #{startIndex} ({start.GroupName}:{start.GroupRelativePath}).");
            }

            uint prev = rawFiles[current].LinkPrev;
            if (prev >= rawFiles.Length)
            {
                var start = rawFiles[startIndex];
                throw new InvalidDataException(
                    $"Indice de link fora da faixa ({prev}) no arquivo #{startIndex} ({start.GroupName}:{start.GroupRelativePath}).");
            }

            int prevIndex = (int)prev;
            if (!seen.Add(prevIndex))
            {
                var start = rawFiles[startIndex];
                throw new InvalidDataException(
                    $"Ciclo detectado na cadeia de links do arquivo #{startIndex} ({start.GroupName}:{start.GroupRelativePath}).");
            }

            if (rawFiles[prevIndex].IsInvalid)
            {
                var start = rawFiles[startIndex];
                throw new InvalidDataException(
                    $"Link aponta para entrada invalida #{prevIndex} no arquivo #{startIndex} ({start.GroupName}:{start.GroupRelativePath}).");
            }

            current = prevIndex;
        }

        return current;
    }

    private static void ReadExactlyOrThrow(MultiVolumeReadStream stream, Span<byte> destination, string entryLabel)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int n = stream.Read(destination[total..]);
            if (n == 0)
            {
                throw new InvalidDataException(
                    $"Fim inesperado de dados em data{stream.CurrentVolume}.cab ao ler {entryLabel} (esperado {destination.Length} bytes, lido {total}).");
            }

            total += n;
        }
    }

    private static string ReadLatin1CString(byte[] data, ulong offset, string sourceName)
    {
        if (!TryReadLatin1CString(data, offset, out var value))
            throw new InvalidDataException($"String terminada em NUL fora dos limites ou nao terminada em {sourceName} (offset=0x{offset:X}).");
        return value;
    }

    private static bool TryReadLatin1CString(byte[] data, ulong offset, out string value)
    {
        value = string.Empty;
        if (offset >= (ulong)data.Length)
            return false;

        int start = checked((int)offset);
        int end = Array.IndexOf(data, (byte)0, start);
        if (end < 0)
            return false;

        value = Encoding.Latin1.GetString(data, start, end - start);
        return true;
    }

    private static ushort ReadUInt16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    private static uint ReadUInt32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static ulong ReadUInt64(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset, 8));

    private static long ToCheckedInt64(ulong value, string label)
    {
        if (value > long.MaxValue)
            throw new InvalidDataException($"Valor excede Int64 em {label}: {value}.");
        return (long)value;
    }

    private sealed record RawFileDescriptor(
        int Index,
        string GroupName,
        string DirectoryName,
        string FileName,
        string GroupRelativePath,
        ushort Flags,
        long ExpandedLength,
        long CompressedLength,
        long DataOffset,
        string DescriptorMd5,
        ushort DirectoryIndex,
        ushort DosDate,
        ushort DosTime,
        uint LinkPrev,
        uint LinkNext,
        byte LinkFlags,
        ushort Volume,
        bool IsInvalid);

    private sealed class ExtractionBuffers
    {
        public readonly byte[] LenBuffer = new byte[2];
        public readonly byte[] CompBuffer = new byte[65536];
        public readonly byte[] OutBuffer = new byte[CopyBufferSize];
    }

    private sealed class VolumeStreamCache : IDisposable
    {
        private readonly IMediaVolumeProvider _provider;
        private int _openVolumeNumber;
        private Stream? _openStream;

        public VolumeStreamCache(IMediaVolumeProvider provider)
        {
            _provider = provider;
        }

        public Stream GetPositionedStream(int volumeNumber, long offset, string entryLabel)
        {
            if (_openStream == null || _openVolumeNumber != volumeNumber)
            {
                _openStream?.Dispose();
                _openStream = null;
                _openVolumeNumber = 0;

                if (!_provider.VolumeExists(volumeNumber))
                    throw new InvalidDataException($"Volume ausente: data{volumeNumber}.cab ao ler {entryLabel}.");

                var stream = _provider.OpenVolume(volumeNumber);
                if (!stream.CanRead || !stream.CanSeek)
                {
                    stream.Dispose();
                    throw new InvalidDataException($"Stream de data{volumeNumber}.cab precisa suportar leitura e busca aleatoria.");
                }

                _openStream = stream;
                _openVolumeNumber = volumeNumber;
            }

            if (offset < 0 || offset > _openStream.Length)
            {
                throw new InvalidDataException(
                    $"Volume truncado: data{volumeNumber}.cab nao contem o offset 0x{offset:X} para {entryLabel} (tamanho {_openStream.Length} bytes).");
            }

            _openStream.Position = offset;
            return _openStream;
        }

        public void Dispose()
        {
            _openStream?.Dispose();
            _openStream = null;
            _openVolumeNumber = 0;
        }
    }

    private sealed class MultiVolumeReadStream : Stream
    {
        private readonly VolumeStreamCache _volumeCache;
        private readonly IReadOnlyDictionary<int, InstallShieldVolumeInfo> _volumes;
        private readonly long _startOffset;
        private readonly long _totalLength;
        private readonly string _entryLabel;

        private int _currentVolume;
        private bool _openedFirst;
        private Stream? _currentStream;
        private long _currentVolumeRemaining;
        private long _totalRemaining;

        public MultiVolumeReadStream(
            VolumeStreamCache volumeCache,
            IReadOnlyDictionary<int, InstallShieldVolumeInfo> volumes,
            int startVolume,
            long startOffset,
            long totalLength,
            string entryLabel)
        {
            _volumeCache = volumeCache;
            _volumes = volumes;
            _currentVolume = startVolume;
            _startOffset = startOffset;
            _totalLength = totalLength;
            _totalRemaining = totalLength;
            _entryLabel = entryLabel;
        }

        public int CurrentVolume => _currentVolume;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _totalLength;

        public override long Position
        {
            get => _totalLength - _totalRemaining;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0 || _totalRemaining == 0)
                return 0;

            int totalRead = 0;
            while (totalRead < buffer.Length && _totalRemaining > 0)
            {
                if (_currentStream == null || _currentVolumeRemaining == 0)
                    AdvanceVolume();

                int toRead = (int)Math.Min(buffer.Length - totalRead, Math.Min(_totalRemaining, _currentVolumeRemaining));
                int read = _currentStream!.Read(buffer.Slice(totalRead, toRead));
                if (read == 0)
                {
                    throw new InvalidDataException(
                        $"Fim inesperado de arquivo em data{_currentVolume}.cab ao ler {_entryLabel}.");
                }

                totalRead += read;
                _totalRemaining -= read;
                _currentVolumeRemaining -= read;
            }

            return totalRead;
        }

        private void AdvanceVolume()
        {
            long offset;
            if (!_openedFirst)
            {
                _openedFirst = true;
                offset = _startOffset;
            }
            else
            {
                _currentVolume++;
                if (!_volumes.TryGetValue(_currentVolume, out var nextVol))
                    throw new InvalidDataException($"Volume ausente: data{_currentVolume}.cab ao continuar {_entryLabel}.");
                offset = nextVol.DataOffset;
            }

            if (!_volumes.TryGetValue(_currentVolume, out var vol))
                throw new InvalidDataException($"Volume ausente: data{_currentVolume}.cab ao ler {_entryLabel}.");

            if (offset < vol.DataOffset)
            {
                throw new InvalidDataException(
                    $"Offset invalido 0x{offset:X} em data{_currentVolume}.cab (menor que 0x{vol.DataOffset:X}) para {_entryLabel}.");
            }

            var stream = _volumeCache.GetPositionedStream(_currentVolume, offset, _entryLabel);
            long available = stream.Length - offset;
            if (available <= 0)
            {
                throw new InvalidDataException(
                    $"Volume truncado: data{_currentVolume}.cab nao tem dados disponiveis no offset 0x{offset:X} para {_entryLabel}.");
            }

            _currentStream = stream;
            _currentVolumeRemaining = available;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
