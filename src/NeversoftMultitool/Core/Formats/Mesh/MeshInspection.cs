// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models.Catalog;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Core.Models.Inspection;
using Slfx77.Multitool.Core.Models.Inspection.Dump;
using Slfx77.Multitool.Core.Models.Sources;
using Slfx77.Multitool.Media.Blender;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.Media.Processing.Models;

namespace NeversoftMultitool.Core.Formats.Mesh;

/// <summary>Inspects original model files with the same registrations listed by the CLI.</summary>
internal static class MeshInspection
{
    private static readonly GbaLevelModelSourceReader GbaLevels = new();
    private static readonly ModelSourceRegistry Readers = new([new DdmModelSourceReader(), new PsxModelSourceReader(), GbaLevels]);
    private static readonly ModelWriterRegistry Writers = new([new ModelGlbWriter(), new ModelBlendWriter()]);

    internal static ModelFormatCatalog Formats(CancellationToken token) =>
        ModelFormatCatalog.Capture(Readers, Writers, token);

    internal static Task<ModelInfoResult> InspectAsync(string path, CancellationToken token) =>
        WithInputAsync(path, token, async (item, resolveSibling, gbaLevel) =>
        {
            var request = new ModelInfoRequest(item, _ => new InspectionCache(),
                gbaLevel ? GbaLevelModelSourceReader.EstimateMemory : EstimateMemory,
                companionResolver: resolveSibling, resolveFidelity: gbaLevel);
            var operation = new ModelInfoOperation(Readers, Writers, ModelProcessMemoryObserver.CreateGate());
            var result = await operation.ExecuteAsync(request, token).ConfigureAwait(false);
            await RetireAsync(result.UnretiredInput, result.UnretiredCache).ConfigureAwait(false);
            return result;
        });

    internal static Task<ModelDumpResult> DumpAsync(string path, Stream output, bool includeNative,
        CancellationToken cancellationToken) =>
        WithInputAsync(path, cancellationToken, async (item, resolveSibling, gbaLevel) =>
        {
            var request = new ModelDumpRequest(item, output, _ => new InspectionCache(),
                gbaLevel ? GbaLevelModelSourceReader.EstimateMemory : EstimateMemory,
                gbaLevel ? ModelReadPurpose.Conversion : ModelReadPurpose.Inspection, includeNative, companionResolver: resolveSibling);
            var operation = new ModelDumpOperation(Readers, ModelProcessMemoryObserver.CreateGate());
            var result = await operation.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            await RetireAsync(result.UnretiredInput, result.UnretiredCache).ConfigureAwait(false);
            return result;
        });

    private static async ValueTask RetireAsync(Stream? input, IModelReadCacheScope? cache)
    {
        try
        {
            if (input is not null) await input.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (cache is not null) await cache.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<TResult> WithInputAsync<TResult>(string path, CancellationToken token,
        Func<ModelInputItem, ModelCompanionResolver, bool, Task<TResult>> run)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        var directory = file.Directory ?? throw new ArgumentException("Expected a model filename.", nameof(path));
        await using var source = new FolderAssetSource(directory.FullName);
        var item = ModelInputItem.File(SourceItem(file, source), file.FullName);
        // GBA geometry uses the decoded artwork's coverage to select collision triangles.
        // Request that same prepared document only for records with the game's binary layout.
        var gbaLevel = GbaLevelModelSourceReader.IsRecordSize(file.Length) &&
            GbaLevels.Probe(await ModelSourceCandidate.CreateAsync(item.Source, token).ConfigureAwait(false)).Kind == ModelProbeKind.Supported;
        return await run(item, ResolveSibling, gbaLevel).ConfigureAwait(false);

        // DOS-era asset names are case-insensitive even on a case-sensitive host.
        // Preserve both occurrences when a folder contains two differently cased candidates.
        ValueTask<IReadOnlyList<ModelSourceItem>> ResolveSibling(ModelSourceItem owner, string name,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<ModelSourceItem> matches = [];
            if (ReferenceEquals(owner.Source, source) && name == Path.GetFileName(name))
            {
                foreach (var sibling in directory.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (sibling.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        matches.Add(SourceItem(sibling, source));
                }
            }
            return ValueTask.FromResult<IReadOnlyList<ModelSourceItem>>(matches);
        }
    }

    // The memory callback receives the source occurrence before its reader identity is available.
    // A renamed file has exactly the same admission reserve as the same bytes under their original name.
    private static ModelMemoryEstimate EstimateMemory(ModelInputItem input)
    {
        var ddm = DdmModelSourceReader.EstimateMemory(input);
        var psx = PsxModelSourceReader.EstimateMemory(input);
        return new ModelMemoryEstimate(Math.Max(ddm.SourceBytes, psx.SourceBytes), Math.Max(ddm.CompanionBytes, psx.CompanionBytes),
            "Pre-probe reserve covers the larger decoded DDM or PSX requirement. " + ddm.Evidence + " " + psx.Evidence);
    }

    private static ModelSourceItem SourceItem(FileInfo file, FolderAssetSource source) =>
        new(source, new AssetEntry(new AssetReference(source.Id, file.Name), file.Length, Provenance: file.FullName));

    private sealed class InspectionCache : IModelReadCacheScope
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
