using System.CommandLine;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool;

public static class Program
{
    private static readonly Func<Command>[] CliCommandFactories =
    [
        PsxCommand.Create,
        RleCommand.Create,
        ArchiveCommand.Create,
        CasCommand.Create,
        WgtCommand.Create,
        PvrCommand.Create,
        ImageCommand.Create,
        InfospaceImageCommand.Create,
        ZodiacLvcCommand.Create,
        ZodiacModelCommand.Create,
        ZodiacSceneCommand.Create,
        ZodiacNativeCommand.Create,
        ZodiacActorSceneCommand.Create,
        ZodiacAnimationCommand.Create,
        ZodiacPedestriansCommand.Create,
        ZodiacFontsCommand.Create,
        GbcBitmapsCommand.Create,
        GbcSpritesCommand.Create,
        GbcThps1ProgramsCommand.Create,
        GbcGenericSpritesCommand.Create,
        GbcSpriteAnimationCommand.Create,
        GbcSpriteOamCommand.Create,
        GbcTextCommand.Create,
        GbcLevelsCommand.Create,
        GbcMapCopiesCommand.Create,
        GbcAudioEventsCommand.Create,
        GbcAudioProgramCommand.Create,
        GbcAudioStreamsCommand.Create,
        GbcCollisionCommand.Create,
        GbcTerrainCommand.Create,
        ThugSpriteCommand.Create,
        ThugSceneCommand.Create,
        Thps4J2MeSpriteCommand.Create,
        Thps4J2MeSceneCommand.Create,
        ThugGameMidletCommand.Create,
        ThugGameMidletSceneCommand.Create,
        P8SceneCommand.Create,
        PgSceneCommand.Create,
        PgBodyCommand.Create,
        PgPoseRenderCommand.Create,
        PgAnimationCommand.Create,
        P8BodyCommand.Create,
        P8PoseCommand.Create,
        P8PoseRenderCommand.Create,
        P8AnimationCommand.Create,
        J2meRiderClipCommand.Create,
        ThawGraphCommand.Create,
        ThawSceneCommand.Create,
        ThawAnimationCommand.Create,
        MascotModelCommand.Create,
        DhjSceneCommand.Create,
        DhjAnimationCommand.Create,
        NgcTexCommand.Create,
        N64TexCommand.Create,
        N64AudioInspectCommand.Create,
        N64AudioFxInspectCommand.Create,
        N64AudioRuntimeInspectCommand.Create,
        N64SfxInspectCommand.Create,
        N64AudioDecodeCommand.Create,
        DdmCommand.Create,
        AudioCommand.Create,
        MidiRenderCommand.Create,
        SmafRenderCommand.Create,
        QbKeyCommand.Create,
        TrgCommand.Create,
        SfdCommand.Create,
        VidCommand.Create,
        StrCommand.Create,
        MeshCommand.Create,
        MeshRenderCommand.Create,
#if WINDOWS_GUI
        ViewerTimingCommand.Create,
        PreviewCensusCommand.Create,
#endif
        ActorThumbnailsCommand.Create,
        CreateSkaterCommand.Create,
        BuildParkCommand.Create,
        RecordsCommand.Create,
        SaveGameCommand.Create,
        PsxMeshCommand.Create,
        NgageSceneCommand.Create,
        PsxMeshDumpCommand.Create,
        PsxAnimDumpCommand.Create,
        PsxAnimExportCommand.Create,
        PsxAnimTraceCommand.Create,
        PsxAnimSurveyCommand.Create,
        Ps2TexCommand.Create,
        RwDffCommand.Create,
        RwBspCommand.Create,
        ColCommand.Create,
        NgcColCommand.Create,
        XbxTexCommand.Create,
        UnpackCommand.Create,
        ChkRenameCommand.Create,
        QbCommand.Create,
        GlbRenderCommand.Create,
        GlbGifCommand.Create,
        GsDumpCommand.Create,
        SkaCommand.Create,
        Thps2XFrontendAnimCommand.Create,
        FntCommand.Create,
        GbaGaxCommand.Create,
        GbaImageCommand.Create,
        GbaMusicCommand.Create,
        GbaLevelCommand.Create,
        GbaDhjLevelCommand.Create,
        GbaDhjModelCommand.Create,
        GbaLevelEntitiesCommand.Create,
        NdsTextureCommand.Create,
        NdsMeshCommand.Create,
        CapabilitiesCommand.Create
    ];

    private static readonly Lazy<HashSet<string>> CliCommandNames = new(static () => CliCommandFactories
        .Select(static factory => factory().Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase));

    [STAThread]
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

#if WINDOWS_GUI
        if (!IsCliMode(args))
        {
            return GuiEntryPoint.Run(args);
        }
#endif

        return RunCli(args);
    }

    /// <summary>Runs one parsed CLI request and preserves clean stdout for inspection reports.</summary>
    /// <param name="args">The original command arguments, including root options and help requests.</param>
    /// <returns>The selected command or parser exit code, with existing commands retaining their banner.</returns>
    private static int RunCli(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var catalog = ExploreStrings.Create();
        var parseResult = BuildRootCommand(catalog).Parse(args);

        var selected = parseResult.CommandResult;
        var isMeshReport = selected.Command.Name is "info" or "formats" or "dump" &&
                           selected.Parent is System.CommandLine.Parsing.CommandResult { Command.Name: "mesh" };
        if (selected.Command.Name is not (CapabilitiesCommand.CommandName or GbcThps1ProgramsCommand.CommandName
                or SaveGameCommand.CommandName) &&
            !isMeshReport)
        {
            AnsiConsole.Write(
                new FigletText("Neversoft Multitool")
                    .Color(Color.Green));
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(catalog.GetString("CLI.Help.Program.Banner"))}[/]");
            AnsiConsole.WriteLine();
        }

        return parseResult.Invoke();
    }

    /// <summary>Constructs the unchanged command grammar with one shared application help catalog.</summary>
    /// <param name="catalog">An optional display snapshot; ordinary callers use the existing application fallback.</param>
    /// <returns>The complete command tree with resolved help and unchanged command actions.</returns>
    internal static RootCommand BuildRootCommand(IStringCatalog? catalog = null)
    {
        catalog ??= ExploreStrings.Create();
        using var helpScope = CliHelp.Use(catalog);
        var rootCommand = new RootCommand(CliHelp.Get("CLI.Help.Program.BuildRootCommand.rootCommand.Help"));

        var noGuiOption = new Option<bool>("-n", "--no-gui")
        {
            Description = CliHelp.Get("CLI.Help.Program.BuildRootCommand.noGuiOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.Program.BuildRootCommand.verboseOption.Help")
        };

        rootCommand.Options.Add(noGuiOption);
        rootCommand.Options.Add(verboseOption);

        foreach (var commandFactory in CliCommandFactories)
        {
            rootCommand.Subcommands.Add(commandFactory());
        }

        rootCommand.SetAction((parseResult, cancellationToken) =>
        {
            _ = cancellationToken;
            PrintUsage(rootCommand, catalog);
            return Task.FromResult(0);
        });

        MeshExportCliOptions.RetainPendingRetirements(rootCommand);
        return rootCommand;
    }

    private static void PrintUsage(RootCommand rootCommand, IStringCatalog catalog)
    {
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(catalog.GetString("CLI.Help.Program.UsageHeading"))}[/]");
        AnsiConsole.MarkupLine("  NeversoftMultitool [green]<command>[/] [[options]]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(catalog.GetString("CLI.Help.Program.CommandsHeading"))}[/]");
        var commandNameWidth = rootCommand.Subcommands.Max(static command => command.Name.Length);
        foreach (var command in rootCommand.Subcommands)
        {
            var name = Markup.Escape(command.Name.PadRight(commandNameWidth));
            var description = Markup.Escape(command.Description ?? string.Empty);
            AnsiConsole.MarkupLine($"  [green]{name}[/]  {description}");
        }
#if WINDOWS_GUI
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(catalog.GetString("CLI.Help.Program.GuiHeading"))}[/]");
        AnsiConsole.MarkupLine("  NeversoftMultitool");
#endif
    }

    internal static bool IsCliMode(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Length > 0 && args.Any(argument =>
            argument.Equals("--no-gui", StringComparison.OrdinalIgnoreCase) ||
            argument.Equals("-n", StringComparison.OrdinalIgnoreCase) ||
            CliCommandNames.Value.Contains(argument));
    }
}
