using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.CLI;

internal static class SkaterMeshCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var profile = new Argument<string>("roster") { Description = CliHelp.Get("CLI.MeshSkater.Input") };
        var id = new Argument<string?>("id")
        {
            Arity = ArgumentArity.ZeroOrOne, Description = CliHelp.Get("CLI.MeshSkater.Id")
        };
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
            return Task.FromResult(Export(parsed.GetValue(profile)!, parsed.GetValue(id), parsed.GetValue(destination)!,
                parsed.GetValue(format), parsed.GetValue(blender), parsed.InvocationConfiguration, token));
        });
        return command;
    }

    internal static string? FindPlayStationRoster(string input)
    {
        if (Directory.Exists(input)) return ThpsPsxInstall.FindExecutable(input);
        return ThpsPsxRoster.IsExecutable(Path.GetFileName(input)) ? input : null;
    }

    private static int Export(string profile, string? id, string destination, string? format, string? blender,
        InvocationConfiguration invocation, CancellationToken token)
    {
        if (id is not null && !MeshRenderCommand.IsValidSkaterId(id))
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
            token.ThrowIfCancellationRequested();
            if (FindPlayStationRoster(profile) is { } executable)
            {
                var roster = ThpsPsxInstall.ReadRoster(executable, token);
                if (roster.Count == 0)
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
                if (id is null)
                {
                    foreach (var entry in roster)
                        invocation.Output.WriteLine($"{Path.GetFileNameWithoutExtension(entry.GameplayFile)}\t{entry.Name}");
                    return 0;
                }
                var skater = roster.FirstOrDefault(entry =>
                    Path.GetFileNameWithoutExtension(entry.GameplayFile).Equals(id, StringComparison.OrdinalIgnoreCase));
                if (skater is null)
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownPsxId", id));
                ExportPlayStation(executable, skater, id, Write, token);
            }
            else if (Thps4PcSkaterCatalog.Find(profile, token) is { } windows)
            {
                if (windows.Entries.Count == 0)
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingOutfits"));
                if (id is null)
                {
                    foreach (var entry in windows.Entries) invocation.Output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                    return 0;
                }
                var skater = windows.Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
                var source = new FileSystemAssetSource(windows.ProfilePath);
                Write(new MeshImportRequest
                {
                    Source = source, FileName = source.EntryName, OutputStem = skater.Id, SourceKind = ModelSourceKind.XbxScene,
                    Thps4PcSkater = skater, CancellationToken = token
                });
            }
            else
            {
                if (Directory.Exists(profile))
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
                if (id is null)
                    throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.ProfileIdRequired"));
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
            MeshExportCliOptions.ExportRequest(request, destination, selected, blender, token, exportStem: request.Thps4PcSkater?.Id, onPublished: result =>
            {
                foreach (var path in result.OutputPaths) invocation.Output.WriteLine(path);
                foreach (var warning in result.Warnings) invocation.Error.WriteLine(warning);
            });
    }

    private static void ExportPlayStation(string executable, ThpsPsxRoster.Entry skater, string outputStem,
        Action<MeshImportRequest> write, CancellationToken token)
    {
        var install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        var loose = ThpsPsxInstall.FindLoose(install, skater);
        var disc = loose is null && FileSystemAssetSource.FindRelativeFile(install, ThpsPsxInstall.DiscName) is { } wad
            ? ArchiveAssetBackend.TryOpen(wad) : null;
        try
        {
            AssetSource model = loose is not null ? new FileSystemAssetSource(loose)
                : ThpsPsxInstall.FindMember(disc, skater)
                    ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshSkater.MissingModel", skater.GameplayFile));
            write(new MeshImportRequest
            {
                Source = model, FileName = model.EntryName, OutputStem = outputStem,
                SourceKind = ModelSourceKind.Psx, PsxSkater = skater, CancellationToken = token
            });
        }
        catch (Exception failure) when (disc != null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, disc.FileSystem);
            disc = null;
            throw;
        }
        finally
        {
            disc?.FileSystem.Dispose();
        }
    }
}
