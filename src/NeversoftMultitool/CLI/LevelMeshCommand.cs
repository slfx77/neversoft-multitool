// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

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
            var executable = Directory.Exists(path)
                ? FileSystemAssetSource.FindRelativeFile(path, Thps1PsxLevelCatalog.ExecutableName)
                : path;
            if (executable is null || !File.Exists(executable) || !Path.GetFileName(executable)
                .Equals(Thps1PsxLevelCatalog.ExecutableName, StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
            var levels = Thps1PsxLevelInstall.ReadCatalog(executable, token);
            if (levels.Count == 0) throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
            if (name is null)
            {
                foreach (var level in levels)
                    invocation.Output.WriteLine($"{level.Name}\t{level.Location}\t{level.GeometryFile}");
                return 0;
            }
            if (!MeshExportCliOptions.TryParseFormat(format, out var selected))
                throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
            var park = levels.FirstOrDefault(row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(row.GeometryFile).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (park is null) throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
            var directory = Path.GetDirectoryName(executable)!;
            var loose = Thps1PsxLevelInstall.FindLoose(directory, park);
            var disc = loose is null && FileSystemAssetSource.FindRelativeFile(directory, Thps1PsxLevelInstall.DiscName) is { } wad
                ? ArchiveAssetBackend.TryOpen(wad) : null;
            using var owner = disc?.FileSystem;
            AssetSource source = loose is not null ? new FileSystemAssetSource(loose)
                : Thps1PsxLevelInstall.FindMember(disc, park)
                    ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.GeometryFile));
            MeshExportCliOptions.ExportRequest(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                SourceKind = ModelSourceKind.Psx,
                Thps1PsxLevel = park,
                OutputStem = Path.GetFileNameWithoutExtension(park.GeometryFile),
                IncludeLevelObjects = includeObjects,
                CancellationToken = token
            }, output, selected, blender, token, onPublished: result =>
            {
                foreach (var file in result.OutputPaths) invocation.Output.WriteLine(file);
                foreach (var warning in result.Warnings) invocation.Error.WriteLine(warning);
            });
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
}
