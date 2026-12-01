// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

/// <summary>Lists and exports the original Downhill Jam handset tracks by their resource names.</summary>
internal static class DhjLevelExportCommand
{
    internal static bool TryRun(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        using var catalog = DhjLevelCatalog.TryOpen(path, token);
        if (catalog is null)
        {
            return false;
        }
        if (name is null)
        {
            foreach (var member in catalog.Tracks)
            {
                token.ThrowIfCancellationRequested();
                var stem = Path.GetFileNameWithoutExtension(member);
                invocation.Output.WriteLine($"{stem}\t{stem}\t{member}");
            }
            return true;
        }

        if (!MeshExportCliOptions.TryParseFormat(options.Format, out var format))
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
        }
        if (!options.IncludeLevelObjects || options.IncludeCollisionOverlay)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshLevel.DhjSceneLayers"));
        }
        var matches = catalog.Tracks.Where(member => DhjLevelCatalog.MatchesTrack(member, name)).ToArray();
        if (matches.Length == 0)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
        }
        if (matches.Length > 1)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name, string.Join(", ", matches)));
        }
        var trackMember = matches[0];
        var scene = catalog.Build(trackMember, token);
        var request = new MeshExportRequest
        {
            OutputDirectory = options.Directory,
            OutputStem = Path.GetFileNameWithoutExtension(trackMember),
            Format = format,
            BlenderHelperPath = options.BlenderHelper,
            CancellationToken = token
        };
        MeshExportCliOptions.ExecuteWithInputRetirement(() => DhjLevelExport.Write(scene, catalog.SourceInputs, request,
            result =>
            {
                foreach (var file in result.OutputPaths)
                {
                    invocation.Output.WriteLine(file);
                }
                foreach (var warning in result.Warnings)
                {
                    invocation.Error.WriteLine(warning);
                }
            }));
        return true;
    }
}
