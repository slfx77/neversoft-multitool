// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.CLI;

internal static class LevelMeshCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var install = new Argument<string>("install") { Description = CliHelp.Get("CLI.MeshLevel.Install") };
        var name = new Argument<string?>("park")
        {
            Arity = ArgumentArity.ZeroOrOne,
            Description = CliHelp.Get("CLI.MeshLevel.Park")
        };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var format = MeshExportCliOptions.CreateFormatOption();
        var blender = MeshExportCliOptions.CreateBlenderHelperOption();
        var terrainOnly = new Option<bool>("--no-level-objects") { Description = CliHelp.Get("CLI.MeshLevel.TerrainOnly") };
        var command = new Command("level", CliHelp.Get("CLI.MeshLevel.Help")) { install, name, output, format, blender, terrainOnly };
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Run(parsed.GetValue(install)!, parsed.GetValue(name), parsed.GetValue(output)!,
                parsed.GetValue(format), parsed.GetValue(blender), !parsed.GetValue(terrainOnly), parsed.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Run(string input, string? name, string output, string? format, string? blender,
        bool includeObjects, InvocationConfiguration invocation, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(input);
            if (Thps4PcParkCatalog.FindManifest(path) is { } manifest)
                RunWindows(manifest, name, output, format, blender, includeObjects, invocation, token);
            else
                RunPlayStation(path, name, output, format, blender, includeObjects, invocation, token);
            return 0;
        }
        catch (Exception error) when (!MeshExportCliOptions.HasPendingRetirement(error) &&
            error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                or ArgumentException or InvalidOperationException or FormatException)
        {
            invocation.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void RunWindows(string manifest, string? name, string output, string? format,
        string? blender, bool includeObjects, InvocationConfiguration invocation, CancellationToken token)
    {
        var levels = Thps4PcParkCatalog.Read(manifest, token);
        if (levels.Count == 0) throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        if (name is null)
        {
            foreach (var level in levels)
                invocation.Output.WriteLine($"{level.Name}\t{level.LevelStem}\t{Path.GetFileName(level.ScenePath)}");
            return;
        }

        var selected = ParseFormat(format);
        var park = levels.FirstOrDefault(row => row.LevelStem.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (park is null)
        {
            var matches = levels.Where(row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
            if (matches.Length > 1)
                throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name,
                    string.Join(", ", matches.Select(row => row.LevelStem))));
            park = matches[0];
        }

        var source = new FileSystemAssetSource(park.ScenePath);
        Export(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            SourceKind = ModelSourceKind.XbxScene,
            OutputStem = park.LevelStem,
            IncludeLevelObjects = includeObjects,
            CancellationToken = token
        }, output, selected, blender, invocation, token);
    }

    private static void RunPlayStation(string path, string? name, string output, string? format,
        string? blender, bool includeObjects, InvocationConfiguration invocation, CancellationToken token)
    {
        var executable = Directory.Exists(path) ? ThpsPsxLevelInstall.FindExecutable(path) : path;
        if (executable is null || !File.Exists(executable))
            throw new FileNotFoundException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        var levels = ThpsPsxLevelInstall.ReadCatalog(executable, token);
        if (levels.Count == 0) throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        if (name is null)
        {
            foreach (var level in levels)
                invocation.Output.WriteLine($"{level.Name}\t{level.Location}\t{level.GeometryFile}");
            return;
        }
        var selected = ParseFormat(format);
        var park = levels.FirstOrDefault(row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(row.GeometryFile).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (park is null) throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
        var directory = Path.GetDirectoryName(executable)!;
        var loose = ThpsPsxLevelInstall.FindLoose(directory, park);
        var disc = loose is null && FileSystemAssetSource.FindRelativeFile(directory, ThpsPsxLevelInstall.DiscName) is { } wad
            ? ArchiveAssetBackend.TryOpen(wad) : null;
        using var owner = disc?.FileSystem;
        AssetSource source = loose is not null ? new FileSystemAssetSource(loose)
            : ThpsPsxLevelInstall.FindMember(disc, park)
                ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.GeometryFile));
        Export(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            SourceKind = ModelSourceKind.Psx,
            ThpsPsxLevel = park,
            OutputStem = Path.GetFileNameWithoutExtension(park.GeometryFile),
            IncludeLevelObjects = includeObjects,
            CancellationToken = token
        }, output, selected, blender, invocation, token);
    }

    private static MeshOutputFormat ParseFormat(string? format)
    {
        if (!MeshExportCliOptions.TryParseFormat(format, out var selected))
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
        return selected;
    }

    private static void Export(MeshImportRequest request, string output, MeshOutputFormat format, string? blender,
        InvocationConfiguration invocation, CancellationToken token)
    {
        MeshExportCliOptions.ExportRequest(request, output, format, blender, token, onPublished: result =>
        {
            foreach (var file in result.OutputPaths) invocation.Output.WriteLine(file);
            foreach (var warning in result.Warnings) invocation.Error.WriteLine(warning);
        });
    }
}
