// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Core.Rendering.Level2d;

internal static class HandsetLevelResources
{
    internal static ArchiveAssetSource? Find(ArchiveAssetBackend archive, string name)
    {
        var entries = archive.FindAllByName(Path.GetFileName(name))
            .Where(entry => string.Equals(entry.FullName, name, StringComparison.Ordinal)).Take(2).ToArray();
        return entries.Length == 1 ? new ArchiveAssetSource(archive, entries[0]) : null;
    }

    internal static byte[] Read(AssetSource source, int maximumBytes, CancellationToken token)
    {
        if (source is ArchiveAssetSource member && member.Entry.Size > maximumBytes)
        {
            throw new InvalidDataException("Handset scene resource exceeds its expected size.");
        }

        using var stream = source.OpenRead(token);
        if (stream.Length > maximumBytes)
        {
            throw new InvalidDataException("Handset scene resource exceeds its expected size.");
        }

        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return bytes;
    }
}
