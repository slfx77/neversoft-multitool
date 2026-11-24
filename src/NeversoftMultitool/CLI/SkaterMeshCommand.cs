using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

internal static class SkaterMeshCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var profile = new Argument<string>("roster") { Description = CliHelp.Get("CLI.MeshSkater.Input") };
        var id = new Argument<string>("id") { Description = CliHelp.Get("CLI.MeshSkater.Id") };
        var format = MeshExportCliOptions.CreateFormatOption();
        var blender = MeshExportCliOptions.CreateBlenderHelperOption();
        var destination = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var command = new Command("skater", CliHelp.Get("CLI.MeshSkater.Help"));
        command.Arguments.Add(profile);
        command.Arguments.Add(id);
        command.Options.Add(destination);
        command.Options.Add(format);
        command.Options.Add(blender);
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Export(parsed.GetValue(profile)!, parsed.GetValue(id)!, parsed.GetValue(destination)!,
                parsed.GetValue(format), parsed.GetValue(blender), parsed.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Export(string profile, string id, string destination, string? format, string? blender,
        InvocationConfiguration invocation, CancellationToken token)
    {
        if (!MeshRenderCommand.IsValidSkaterId(id))
        {
            invocation.Error.WriteLine(CliHelp.Get("CLI.Console.MeshRender.InvalidSkaterId"));
            return 1;
        }
        if (!MeshExportCliOptions.TryParseFormat(format, out var selected))
        {
            invocation.Error.WriteLine(CliHelp.Get("CLI.MeshSkater.Format"));
            return 1;
        }
        try
        {
            if (Path.GetFileName(profile).Equals(Thps2PsxRoster.ExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                var skater = Thps2PsxInstall.ReadRoster(profile, token).FirstOrDefault(entry =>
                    Path.GetFileNameWithoutExtension(entry.GameplayFile).Equals(id, StringComparison.OrdinalIgnoreCase));
                if (skater is null)
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownPsxId", id));
                var install = Path.GetDirectoryName(Path.GetFullPath(profile))!;
                var loose = Thps2PsxInstall.FindLoose(install, skater);
                var disc = loose is null && FileSystemAssetSource.FindRelativeFile(install, Thps2PsxInstall.DiscName) is { } wad
                    ? ArchiveAssetBackend.TryOpen(wad) : null;
                using var lifetime = disc?.FileSystem;
                AssetSource model = loose is not null ? new FileSystemAssetSource(loose)
                    : Thps2PsxInstall.FindMember(disc, skater)
                        ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshSkater.MissingModel", skater.GameplayFile));
                Write(new MeshImportRequest
                {
                    Source = model, FileName = model.EntryName, OutputStem = id, SourceKind = ModelSourceKind.Psx,
                    Thps2PsxSkater = skater, CancellationToken = token
                });
            }
            else
            {
                var source = new FileSystemAssetSource(profile);
                Write(new MeshImportRequest
                {
                    Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
                    Thps3SkaterId = id, CancellationToken = token
                });
            }
            return 0;
        }
        catch (Exception e) when (!MeshExportCliOptions.HasPendingRetirement(e) &&
            e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                or ArgumentException or InvalidOperationException or FormatException)
        {
            invocation.Error.WriteLine(e.Message);
            return 1;
        }

        void Write(MeshImportRequest request) =>
            MeshExportCliOptions.ExportRequest(request, destination, selected, blender, token, onPublished: result =>
            {
                foreach (var path in result.OutputPaths) invocation.Output.WriteLine(path);
                foreach (var warning in result.Warnings) invocation.Error.WriteLine(warning);
            });
    }
}
