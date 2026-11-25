// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Opens one original THUG2 Xbox PRX for a synchronous read and retires it before publishing detached data.</summary>
internal static class Thug2XbxPrxPackage
{
    internal static bool IsPhysical(ArchiveAssetBackend backend) => backend.Type == ArchiveAssetType.CompressedPre
        && backend.FileSystem is FileArchiveFileSystem { Parent: null }
        && backend.ArchivePath.EndsWith(".prx", StringComparison.OrdinalIgnoreCase);

    internal static bool Matches(ArchiveAssetBackend backend, string path) => IsPhysical(backend)
        && string.Equals(Path.GetFullPath(backend.ArchivePath), Path.GetFullPath(path),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Returns a detached script, park or collision only after successful package retirement.</summary>
    /// <param name="path">The exact, uniquely resolved physical PRX.</param>
    /// <param name="read">Reads the borrowed backend synchronously and returns data independent of its lifetime.</param>
    /// <param name="token">Cancels before opening and before publishing the result.</param>
    internal static T? Read<T>(string path, Func<ArchiveAssetBackend, T?> read, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        if (!CompressedPreArchive.IsCompressedPre(path) || ArchiveAssetBackend.TryOpen(path) is not { } backend)
        {
            return null;
        }
#pragma warning disable CA2000 // RetireOwner closes this package on success. RetireFailedAdmission or the failure's retry owner preserves it on failure.
        var owner = new MediaInputOwner(new ExploreArchiveOwner(backend.FileSystem));
#pragma warning restore CA2000
        T? value;
        try
        {
            token.ThrowIfCancellationRequested();
            value = Matches(backend, path) ? read(backend) : null;
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], nameof(Thug2XbxPrxPackage));
            throw;
        }
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "Thug2XbxPrxPackage.Retirement",
                [[StreamingMediaProcess.RetirementDataKey]], []);
            failure.Data[StreamingMediaProcess.RetirementDataKey] = pending == null ? owner : new MediaInputOwner(pending, owner);
            throw;
        }
        token.ThrowIfCancellationRequested();
        return value;
    }
}
