// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.IO;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Reads named original scripts from the split script package of the selected WorldZone's game. A script is asked for by its
///     name in the PS2 version; in the Windows version the name ends with <c>.wpc</c>.
/// </summary>
internal static class Ps2WorldzoneGameScripts
{
    private const string Package = "pak/qb.pak.ps2";
    private const string Companion = "pak/qb.pab.ps2";
    private static readonly uint ScriptType = QbChecksum.HashLower(".qb");

    internal static QbFile? TryRead(AssetSource worldzone, string memberPath, CancellationToken token)
        => Read(worldzone, null, memberPath, null, token)?.First;

    /// <summary>Shares one package listing and retained PAB across both reads. Zone bytes belong to the selected source.</summary>
    internal static (QbFile First, QbFile Second)? TryReadPair(AssetSource worldzone, byte[] zoneBytes,
        string firstPath, string secondPath, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(zoneBytes);
        var pair = Read(worldzone, zoneBytes, firstPath, secondPath, token);
        return pair is { } found && found.Second is { } second ? (found.First, second) : null;
    }

    private static (QbFile First, QbFile? Second)? Read(AssetSource worldzone, byte[]? zoneBytes, string memberPath,
        string? otherPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Normalize(memberPath);
        var other = otherPath is null ? null : Normalize(otherPath);
        if (path is null || otherPath is not null && other is null)
        {
            return null;
        }
        try
        {
            var install = Ps2WorldzoneInstall.FromZone(worldzone, token);
            if (install?.Find(Package, token) is not { } package || install.Find(Companion, token) is not { } companion ||
                !(zoneBytes is null ? IsWorldzone(worldzone, token) : Ps2WorldzoneDetection.IsWorldzonePak(zoneBytes)))
            {
                return null;
            }
            using var primary = package.OpenRead(token);
            using var secondary = companion.OpenRead(token);
            using var prepared = new PakArchivePreparation(primary, package.EntryName);
            prepared.Initialize(token);
            if (!prepared.IsArchive)
            {
                return null;
            }
            if (IsInWindows(worldzone))
            {
                (path, other) = (InWindows(path), other is null ? null : InWindows(other));
            }

            var entries = PakArchive.GetTypedEntries(prepared, hasPab: true);
            var pab = prepared.GetCompanion(secondary, token);
            var first = ReadMember(prepared.Data, pab, entries, path, token);
            if (first is null)
            {
                return null;
            }
            return (first, other is null ? null : ReadMember(prepared.Data, pab, entries, other, token));
        }
        catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException
                   or ArgumentException or OverflowException or NotSupportedException or IndexOutOfRangeException) &&
               ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? Normalize(string path) =>
        AssetSource.NormalizeRelativeCompanionPath(path) is { } relative &&
        relative.EndsWith(".qb.ps2", StringComparison.OrdinalIgnoreCase) ? relative : null;

    private static bool IsInWindows(AssetSource worldzone) => worldzone.EntryName.EndsWith(".wpc", StringComparison.OrdinalIgnoreCase);

    private static string InWindows(string path) => path[..^".ps2".Length] + ".wpc";

    private static bool IsWorldzone(AssetSource source, CancellationToken token)
    {
        using var input = source.OpenRead(token);
        using var cursor = new BorrowedReadOnlyRangeStream(input, 0, input.Length, token);
        using var prepared = new PakArchivePreparation(cursor, source.EntryName);
        prepared.Initialize(token);
        if (!prepared.IsArchive)
        {
            return false;
        }

        // The shops and other single rooms of the Windows version have no placement entry.
        var entries = PakArchive.GetTypedEntries(prepared);
        return Ps2WorldzoneDetection.HasWorldzoneEntries(entries) || (IsInWindows(source) &&
            entries.Exists(static entry => entry.TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash));
    }

    private static QbFile? ReadMember(PakArchiveData pak, PakArchiveData? pab,
        List<(uint TypeHash, ArchiveEntry Entry)> entries, string path, CancellationToken token)
    {
        if (Find(entries, path, token) is not { } script ||
            !PakArchive.TryResolveEntryData(script, pak, pab, out var data, out var position))
        {
            return null;
        }
        using var payload = new BorrowedReadOnlyRangeStream(data.GetPayloadStream(), position, script.Size, token);
        var header = new byte[28];
        payload.ReadExactly(header);
        if (!QbSectionParser.IsSectionedQb(header) || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != payload.Length)
        {
            return null;
        }
        payload.Position = 0;
        return QbFile.Parse(payload, script.FullName, token);
    }

    private static ArchiveEntry? Find(List<(uint TypeHash, ArchiveEntry Entry)> entries, string path, CancellationToken token)
    {
        var key = QbChecksum.HashLower(path.Replace('/', '\\'));
        ArchiveEntry? found = null;
        foreach (var (type, entry) in entries)
        {
            token.ThrowIfCancellationRequested();
            var samePath = entry.FullName.Equals(path, StringComparison.OrdinalIgnoreCase);
            if (!samePath && entry.PakAssetChecksum != key)
            {
                continue;
            }
            if (found is not null || !samePath || entry.PakAssetChecksum != key || type != ScriptType ||
                (entry.PakFlags & 0x20) == 0 || entry.Size is < 28 or > int.MaxValue)
            {
                return null;
            }
            found = entry;
        }
        return found;
    }
}
