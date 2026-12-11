// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.IO;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads the original Wii name table used by serialized ghost appearances.</summary>
internal static class DhjWiiGhostAppearance
{
    private const string ScriptPath = "scripts/game/misc/compress.qb.ngc";
    private const string TableName = "WriteToBuffer_CompressionLookupTable_8";
    private const long MaximumScriptBytes = 64 * 1024;
    private static readonly uint ScriptType = Key.HashLower(".qb");

    internal static string RequireInstallRoot(string qbPackage)
    {
        if (Path.GetDirectoryName(qbPackage) is not { Length: > 0 } pakDirectory
            || !string.Equals(Path.GetFileName(pakDirectory), "pak", StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(pakDirectory) is not { Length: > 0 } install)
        {
            throw new InvalidDataException("Replay assets require qb.pak.ngc in the original Wii installation's pak directory.");
        }
        return install;
    }

    /// <summary>Returns detached checksums after retiring the explicitly selected original package.</summary>
    /// <param name="qbPackagePath">The physical Wii qb.pak.ngc, without an inferred sibling or installation.</param>
    /// <param name="token">Cancels source reads, member selection and literal decoding.</param>
    /// <returns>The original ordered 8-bit compression table; no process-wide table is retained.</returns>
    /// <exception cref="InvalidDataException">The package, exact script occurrence or literal table is invalid.</exception>
    internal static IReadOnlyList<uint> ReadNameTable(string qbPackagePath, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(qbPackagePath);
        token.ThrowIfCancellationRequested();
        if (!Path.GetFileName(qbPackagePath).Equals("qb.pak.ngc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Ghost appearance names require the original Wii qb.pak.ngc.");
        }
        using var primary = File.OpenRead(qbPackagePath);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(primary, token);
        return ReadNameTable(primary, entries, token);
    }

    internal static uint[] ReadNameTable(Stream primary, IReadOnlyList<ArchiveEntry> entries, CancellationToken token)
    {
        var script = ReadNamedScript(primary, entries, ScriptPath, MaximumScriptBytes, token);
        var table = script.RequireGlobal(TableName);
        if (table.Kind != QbTokenType.StartArray)
        {
            throw new InvalidDataException("The original 8-bit name table is not a literal array.");
        }
        var names = new List<uint>();
        foreach (var value in table.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (value.Kind != QbTokenType.Name || names.Count == 256)
            {
                throw new InvalidDataException("The original 8-bit name table must contain at most 256 names.");
            }
            names.Add(value.Key);
        }
        if (names.Count == 0)
        {
            throw new InvalidDataException("The original 8-bit name table is empty.");
        }
        return names.ToArray();
    }

    internal static Thps3ProQb ReadNamedScript(Stream primary, IReadOnlyList<ArchiveEntry> entries,
        string scriptPath, long maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scriptKey = Key.HashLower(scriptPath.Replace('/', '\\'));
        ArchiveEntry? found = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var samePath = entry.FullName.Replace('\\', '/').Equals(scriptPath, StringComparison.OrdinalIgnoreCase);
            if (!samePath && entry.PakAssetChecksum != scriptKey)
            {
                continue;
            }
            if (found is not null || !samePath || entry.PakAssetChecksum != scriptKey
                || entry.PakTypeHash != ScriptType)
            {
                throw new InvalidDataException($"The original Wii script '{scriptPath}' is ambiguous or invalid.");
            }
            found = entry;
        }
        if (found is null)
        {
            throw new InvalidDataException($"The original Wii script '{scriptPath}' is missing.");
        }
        return ReadSectionedScript(primary, found, scriptPath, maximumBytes, token);
    }

    internal static Thps3ProQb ReadSectionedScript(Stream primary, ArchiveEntry entry, string scriptPath,
        long maximumBytes, CancellationToken token, bool literalGlobalsOnly = false)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Size < 28 || entry.Size > maximumBytes || entry.Offset < 0
            || entry.Offset > primary.Length - entry.Size)
        {
            throw new InvalidDataException($"The Wii script '{scriptPath}' has an invalid physical range.");
        }

        using var stream = new BorrowedReadOnlyRangeStream(primary, entry.Offset, entry.Size);
        Span<byte> prefix = stackalloc byte[28];
        stream.ReadExactly(prefix);
        if (BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]) != entry.Size ||
            !QbSectionParser.IsSectionedQb(prefix.ToArray()))
        {
            throw new InvalidDataException($"The Wii script '{scriptPath}' is not a complete big-endian sectioned QB.");
        }
        stream.Position = 0;
        var file = literalGlobalsOnly
            ? new QbFile
            {
                FileName = scriptPath,
                Tokens = QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(stream, token), scriptPath)
            }
            : QbFile.Parse(stream, scriptPath, token);
        return new Thps3ProQb(file, token);
    }

    internal static byte[] ReadMember(Stream input, ArchiveEntry entry, int maximumSize)
    {
        if (entry.Size <= 0 || entry.Size > maximumSize || entry.Offset < 0 || entry.Offset > input.Length - entry.Size)
        {
            throw new InvalidDataException($"Invalid Wii asset range for {entry.PakAssetChecksum:X8}.");
        }
        var data = new byte[checked((int)entry.Size)];
        input.Position = entry.Offset;
        input.ReadExactly(data);
        return data;
    }
}
