// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.IO;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads one named original script from the selected WorldZone's split THAW PS2 game package.</summary>
internal static class Ps2WorldzoneGameScripts
{
    private const string Package = "pak/qb.pak.ps2";
    private const string Companion = "pak/qb.pab.ps2";
    private static readonly uint ScriptType = QbChecksum.HashLower(".qb");

    internal static QbFile? TryRead(AssetSource worldzone, string memberPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = AssetSource.NormalizeRelativeCompanionPath(memberPath);
        if (path is null || !path.EndsWith(".qb.ps2", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            var install = Ps2WorldzoneInstall.FromZone(worldzone, token);
            if (install?.Find(Package, token) is not { } package || install.Find(Companion, token) is not { } companion ||
                !IsWorldzone(worldzone, token))
            {
                return null;
            }
            using var primary = package.OpenRead(token);
            using var secondary = companion.OpenRead(token);
            using var prepared = new PakArchivePreparation(primary, package.EntryName);
            prepared.Initialize(token);
            if (!prepared.IsArchive || Find(prepared, path, token) is not { } script)
            {
                return null;
            }
            var pab = prepared.GetCompanion(secondary, token);
            if (!PakArchive.TryResolveEntryData(script, prepared.Data, pab, out var data, out var position))
            {
                return null;
            }
            using var payload = new BorrowedReadOnlyRangeStream(data.GetPayloadStream(), position, script.Size, token);
            var header = new byte[28];
            payload.ReadExactly(header);
            if (!QbSectionParser.IsSectionedQb(header) ||
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != payload.Length)
            {
                return null;
            }
            payload.Position = 0;
            return QbFile.Parse(payload, script.FullName, token);
        }
        catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException
                   or ArgumentException or OverflowException or NotSupportedException or IndexOutOfRangeException) &&
               ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool IsWorldzone(AssetSource source, CancellationToken token)
    {
        using var input = source.OpenRead(token);
        using var cursor = new BorrowedReadOnlyRangeStream(input, 0, input.Length, token);
        using var prepared = new PakArchivePreparation(cursor, source.EntryName);
        prepared.Initialize(token);
        return prepared.IsArchive && Ps2WorldzoneDetection.HasWorldzoneEntries(PakArchive.GetTypedEntries(prepared));
    }

    private static ArchiveEntry? Find(PakArchivePreparation package, string path, CancellationToken token)
    {
        var key = QbChecksum.HashLower(path.Replace('/', '\\'));
        ArchiveEntry? found = null;
        foreach (var (type, entry) in PakArchive.GetTypedEntries(package, hasPab: true))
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
