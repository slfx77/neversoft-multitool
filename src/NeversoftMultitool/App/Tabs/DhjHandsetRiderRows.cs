// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

/// <summary>Models rows for the named riders in a recognized Downhill Jam handset package.</summary>
internal static class DhjHandsetRiderRows
{
    internal static MeshFileEntry Create(DhjLevelCatalog catalog, DhjHandsetRider rider, string input, string? folder)
    {
        var source = catalog.GetPhysicalRiderPath(rider);
        var packed = string.Equals(input, source, StringComparison.Ordinal);
        var relative = folder is null ? Path.GetFileName(source) : Path.GetRelativePath(folder, source);
        var selection = new Selection(input, rider);
        return new MeshFileEntry
        {
            BrowserName = rider.Name,
            FileName = Path.GetFileName(rider.Member),
            FilePath = packed ? selection.Identity : source,
            Source = new FileSystemAssetSource(source),
            RelativePath = packed ? $"{relative}/{rider.Member}" : relative,
            Format = "Downhill Jam J2ME Rider",
            DhjHandsetRider = selection,
            ObjectCount = 0,
            MeshCount = 0,
            IsChecked = false
        };
    }

    internal sealed record Selection(string Input, DhjHandsetRider Rider)
    {
        internal string Identity => $"{Input}::{Rider.Member}";

        internal ModelDocument Build(CancellationToken token)
        {
            using var catalog = Open(token);
            return catalog.BuildRider(Rider, null, token);
        }

        internal MeshExportResult Export(MeshExportRequest request, Action<MeshExportResult>? onPublished)
        {
            using var catalog = Open(request.CancellationToken);
            return DhjHandsetRiderExport.Write(catalog, Rider, request, onPublished);
        }

        private DhjLevelCatalog Open(CancellationToken token) => DhjLevelCatalog.TryOpen(Input, token)
            ?? throw new InvalidDataException("The original Downhill Jam rider package is unavailable.");
    }
}
