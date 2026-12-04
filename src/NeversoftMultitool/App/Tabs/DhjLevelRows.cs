// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

/// <summary>Projects packed and extracted Downhill Jam handset tracks into the Levels browser.</summary>
internal static class DhjLevelRows
{
    internal const string Format = "Downhill Jam J2ME";

    internal static IReadOnlyList<MeshFileEntry> Read(string input, string? folder, CancellationToken token,
        bool includeRiders = false)
    {
        using var catalog = TryScan(input, token);
        if (catalog is null)
        {
            return [];
        }

        var rows = new List<MeshFileEntry>(catalog.Tracks.Count);
        var fullInput = Path.GetFullPath(input);
        foreach (var member in catalog.Tracks)
        {
            token.ThrowIfCancellationRequested();
            var source = catalog.GetPhysicalSourcePath(member);
            var packed = string.Equals(source, fullInput, StringComparison.Ordinal);
            var relative = folder is null ? Path.GetFileName(source) : Path.GetRelativePath(folder, source);
            var selection = new Selection(fullInput, member);
            rows.Add(new MeshFileEntry
            {
                BrowserName = Path.GetFileNameWithoutExtension(member),
                FileName = Path.GetFileName(member),
                FilePath = packed ? selection.Identity : source,
                Source = new FileSystemAssetSource(source),
                RelativePath = packed ? $"{relative}/{member}" : relative,
                Format = Format,
                DhjLevel = selection,
                ObjectCount = 0,
                MeshCount = 0,
                IsChecked = false
            });
        }
        if (includeRiders)
        {
            IReadOnlyList<DhjHandsetRider> riders;
            try
            {
                riders = catalog.Riders;
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // The independent track data remains useful in a package with a missing rider bank.
                token.ThrowIfCancellationRequested();
                return rows;
            }
            foreach (var rider in riders)
            {
                token.ThrowIfCancellationRequested();
                rows.Add(DhjHandsetRiderRows.Create(catalog, rider, fullInput, folder));
            }
        }
        return rows;
    }

    internal static MeshFileEntry? Select(string input, string name, CancellationToken token)
    {
        var rows = Read(input, null, token);
        if (rows.Count == 0)
        {
            return null;
        }
        var matches = rows.Where(row => DhjLevelCatalog.MatchesTrack(row.DhjLevel!.Member, name)).ToArray();
        return matches switch
        {
            [var track] => track,
            [] => throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name)),
            _ => throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name,
                string.Join(", ", matches.Select(row => row.DhjLevel!.Member))))
        };
    }

    private static DhjLevelCatalog? TryScan(string input, CancellationToken token)
    {
        try
        {
            return DhjLevelCatalog.TryOpen(input, token);
        }
        catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException)
        {
            // A malformed or unrelated JAR must not cancel the other packages in a folder scan.
            return null;
        }
    }

    internal sealed record Selection(string Input, string Member)
    {
        internal string Identity => $"{Input}::{Member}";

        internal MeshPreviewResult Prepare(CancellationToken token)
        {
            using var catalog = Open(token);
            var scene = catalog.Build(Member, token);
            if (!DhjLevelSceneAdapter.TryAdapt(scene, Identity, out var native, out var reason, token))
            {
                return new MeshPreviewResult(null, scene.Scene.TriangleCount, [], reason, Format)
                {
                    UnsupportedReason = reason
                };
            }

            return new MeshPreviewResult(null, scene.Scene.TriangleCount, [], null, Format)
            {
                SharedScene = native,
                DisplayBlends = MeshNativePreviewPreparation.GetParkBlends(native, token)
            };
        }

        internal MeshExportResult Export(MeshExportRequest request, Action<MeshExportResult>? onPublished)
        {
            var token = request.CancellationToken;
            using var catalog = Open(token);
            var scene = catalog.Build(Member, token);
            return DhjLevelExport.Write(scene, catalog.SourceInputs, request, onPublished);
        }

        private DhjLevelCatalog Open(CancellationToken token) => DhjLevelCatalog.TryOpen(Input, token) ??
            throw new InvalidDataException($"The original Downhill Jam track source is unavailable: {Input}");
    }
}
