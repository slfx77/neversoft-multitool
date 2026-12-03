// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool;

internal static class NavigationMeshRows
{
    internal static MeshFileEntry? TryCreate(AssetSource source, string displayPath, string relativePath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource archived)
        {
            if (archived.Backend.Type != ArchiveAssetType.Pak || archived.Entry.PakTypeHash != QbNavigationMesh.PakTypeHash ||
                archived.Entry.Size is < QbNavigationMesh.HeaderSize or > QbNavigationMesh.MaxBytes)
            {
                return null;
            }

            relativePath = archived.Entry.FullName;
        }

        try
        {
            using var stream = source.OpenRead(token);
            var size = stream.Length;
            if (size is < QbNavigationMesh.HeaderSize or > QbNavigationMesh.MaxBytes)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[QbNavigationMesh.HeaderSize];
            stream.ReadExactly(header);
            token.ThrowIfCancellationRequested();
            if (!QbNavigationMesh.TryInspectGeometryHeader(header, size, out var triangleCount))
            {
                return null;
            }

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = relativePath,
                Format = QbNavigationMesh.DisplayFormat,
                ObjectCount = 1,
                MeshCount = 1,
                TriangleCount = triangleCount,
                Source = source
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }
}
