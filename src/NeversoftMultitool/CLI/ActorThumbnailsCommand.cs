using System.CommandLine;

namespace NeversoftMultitool.CLI;

/// <summary>Exports the Models gallery's skater portraits from an installed game.</summary>
public static class ActorThumbnailsCommand
{
    public static Command Create()
    {
#if WINDOWS_GUI
        return Create(GbcActorThumbnailExport.RunAsync, ActorThumbnailExport.RunPosedRemixAsync);
#else
        return Create(GbcActorThumbnailExport.RunAsync);
#endif
    }

    internal static Command Create(Func<string, string, int, TextWriter, TextWriter, CancellationToken, Task<int>>? export,
        Func<string, string, int, TextWriter, TextWriter, CancellationToken, Task<int>>? render = null)
    {
        var catalog = CliHelp.Catalog;
        var install = new Argument<string>("install") { Description = CliHelp.Get("CLI.ActorThumbnails.Install") };
        var destination = new Option<string>("-o", "--output")
        {
            Required = true,
            Description = CliHelp.Get("CLI.ActorThumbnails.Output")
        };
        var size = new Option<int>("--size")
        {
            DefaultValueFactory = _ => 96,
            Description = CliHelp.Get("CLI.ActorThumbnails.Size")
        };
        var renderedPortraits = new Option<bool>("--rendered-portraits")
        {
            Description = CliHelp.Get("CLI.ActorThumbnails.RenderedPortraits")
        };
        var command = new Command("generate-actor-thumbnails", CliHelp.Get("CLI.ActorThumbnails.Description"));
        command.Arguments.Add(install);
        command.Options.Add(destination);
        command.Options.Add(size);
        command.Options.Add(renderedPortraits);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            token.ThrowIfCancellationRequested();
            var error = parsed.InvocationConfiguration.Error;
            var posed = parsed.GetValue(renderedPortraits);
            var write = posed ? render : export;
            if (write is null)
            {
                await error.WriteLineAsync(CliHelp.Get(posed
                    ? "CLI.ActorThumbnails.RenderedPortraitsUnsupported" : "CLI.ActorThumbnails.Unsupported")).ConfigureAwait(false);
                return 2;
            }

            var pixels = parsed.GetValue(size);
            if (pixels is < 1 or > 1024)
            {
                await error.WriteLineAsync(CliHelp.Get("CLI.ActorThumbnails.InvalidSize")).ConfigureAwait(false);
                return 1;
            }
            var source = parsed.GetValue(install)!;
            if (!Directory.Exists(source) && !File.Exists(source))
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.MissingInstall", source)).ConfigureAwait(false);
                return 1;
            }
            var target = parsed.GetValue(destination)!;
            if (string.IsNullOrWhiteSpace(target) || File.Exists(target))
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.InvalidOutput", target)).ConfigureAwait(false);
                return 1;
            }
            try
            {
                return await write(Path.GetFullPath(source), Path.GetFullPath(target), pixels,
                    parsed.InvocationConfiguration.Output, error, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
                return 1;
            }
        });
        return command;
    }
}
