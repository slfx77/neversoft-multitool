// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Joins exact MDL parent resources from the writer's existing ordered PAK entry list.</summary>
internal static class Ps2WorldzoneGroupSources
{
    /// <summary>Returns unique resident owners only; unresolved relationships keep their source draw order.</summary>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static Dictionary<long, long> Read(
        IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, long sourceLength, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var owners = new Dictionary<long, long>();
        var byKey = entries.Select(static (item, ordinal) => (item.Entry, ordinal))
            .ToLookup(static item => item.Entry.PakAssetChecksum);
        var byOffset = entries.ToLookup(static item => item.Entry.Offset);
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var (type, model) = entries[index];
            if (type is not (0x7EA7357B or 0x9BCC234D) || model.PakParentChecksum == 0 ||
                !IsResident(model, sourceLength) || byOffset[model.Offset].Count() != 1)
            {
                continue;
            }
            // Resource lookup uses word 6, not the closest preceding TEX or a texel checksum.
            var matches = byKey[model.PakParentChecksum].ToArray();
            if (matches.Length == 1 && matches[0].ordinal < index &&
                matches[0].Entry.PakTypeHash is 0x8BFA5E8E or 0x2B0A3095 &&
                IsResident(matches[0].Entry, sourceLength) && byOffset[matches[0].Entry.Offset].Count() == 1)
            {
                owners.Add(model.Offset, matches[0].Entry.Offset);
            }
        }
        token.ThrowIfCancellationRequested();
        return owners;
    }

    private static bool IsResident(ArchiveEntry entry, long length) =>
        !entry.InCompanion && entry.Offset >= 0 && entry.Size > 0 &&
        entry.Offset <= length && entry.Size <= length - entry.Offset;
}
