using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks the ordered public CLI catalog and Windows dispatch without opening a GUI.</summary>
public sealed class ProgramCommandRegistryTests
{
    private static readonly string[] ExpectedCommandNames =
    [
        "psx",
        "rle",
        "archive",
        "cas",
        "wgt",
        "pvr",
        "image",
        "j2me-images",
        "zodiac-lvc",
        "zodiac-model",
        "zodiac-scene",
        "zodiac-native",
        "zodiac-actor-scene",
        "zodiac-animation",
        "zodiac-pedestrians",
        "zodiac-fonts",
        "gbc-bitmaps",
        "gbc-sprites",
        "gbc-programs",
        "gbc-generic-sprites",
        "gbc-sprite-animation",
        "gbc-sprite-oam",
        "gbc-text",
        "gbc-levels",
        "gbc-map-copies",
        "gbc-audio-events",
        "gbc-audio-program",
        "gbc-audio-streams",
        "gbc-collision",
        "gbc-terrain",
        "thug-sprites",
        "thug-scene",
        "thps4-j2me-sprites",
        "thps4-j2me-scene",
        "thug-gamemidlet",
        "thug-gamemidlet-scene",
        "p8-scene",
        "pg-scene",
        "pg-body",
        "pg-pose-render",
        "pg-animation",
        "p8-sprites",
        "p8-poses",
        "p8-pose-render",
        "p8-animation",
        "rider-clip",
        "thaw-graph",
        "thaw-scene",
        "thaw-animation",
        "mascot-model",
        "dhj-scene",
        "dhj-animation",
        "ngctex",
        "n64tex",
        "n64-audio-inspect",
        "n64-audio-fx-inspect",
        "n64-audio-runtime-inspect",
        "n64-sfx-inspect",
        "n64-audio-decode",
        "ddm",
        "audio",
        "midi-render",
        "smaf-render",
        "qbkey",
        "trg",
        "sfd",
        "vid",
        "str",
        "mesh",
        "mesh-render",
        "generate-actor-thumbnails",
        "create-skater",
        "build-park",
        "records",
        "savegame",
        "psx-mesh",
        "ngage-scene",
        "psx-mesh-dump",
        "psxanim",
        "psx-anim-export",
        "psx-anim-trace",
        "psx-anim-survey",
        "ps2tex",
        "rwdff",
        "rwbsp",
        "col",
        "ngccol",
        "xbxtex",
        "unpack",
        "chk-rename",
        "qb",
        "glb-render",
        "glb-gif",
        "gsdump",
        "ska",
        "thps2x-anim",
        "fnt",
        "gba-audio",
        "gba-image",
        "gba-music",
        "gba-level",
        "gba-dhj-level",
        "gba-dhj-model",
        "gba-level-entities",
        "nds-texture",
        "nds-mesh",
        "capabilities",
    ];

    /// <summary>The existing commands keep their order and names while the capabilities route remains unique and described.</summary>
    [Fact]
    public void BuildRootCommand_RegistersThePinnedPublicCatalogInOrder()
    {
        var rootCommand = Program.BuildRootCommand();
        var actualNames = rootCommand.Subcommands
            .Select(static command => command.Name)
            .ToArray();

        Assert.Equal(ExpectedCommandNames, actualNames);
        Assert.Equal(
            actualNames.Length,
            actualNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(
            rootCommand.Subcommands,
            static command => Assert.False(string.IsNullOrWhiteSpace(command.Description)));

        // These legacy entry points were deliberately superseded by mesh.
        Assert.DoesNotContain("ps2scene", actualNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ps2geom", actualNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("xbxscene", actualNames, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every catalog name selects CLI mode, retaining root flags and excluding superseded or unknown commands.</summary>
    [Fact]
    public void IsCliMode_RecognizesTheWholeCatalogWithoutWinUi()
    {
        foreach (var commandName in ExpectedCommandNames)
        {
            Assert.True(Program.IsCliMode([commandName]));
            Assert.True(Program.IsCliMode([commandName.ToUpperInvariant()]));
        }

        Assert.True(Program.IsCliMode(["-n"]));
        Assert.True(Program.IsCliMode(["--no-gui"]));
        Assert.False(Program.IsCliMode([]));
        Assert.False(Program.IsCliMode(["unknown-command"]));
        Assert.False(Program.IsCliMode(["ps2scene"]));
        Assert.False(Program.IsCliMode(["ps2geom"]));
        Assert.False(Program.IsCliMode(["xbxscene"]));
    }

    /// <summary>Every authored description localizes while the complete public command grammar is retained.</summary>
    [Fact]
    public void BuildRootCommand_LocalizesEveryAuthoredDescriptionWithoutChangingGrammar()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var english = Program.BuildRootCommand(ExploreStrings.Create(culture));
        var pseudo = Program.BuildRootCommand(ExploreStrings.Create(culture, pseudoLocalize: true));

        AssertLocalizedCommand(english, pseudo);
        Assert.Equal(ExpectedCommandNames, pseudo.Subcommands.Select(static command => command.Name));
    }

    /// <summary>Actual localized help bypasses the capture action and retains ordinary invariant option defaults.</summary>
    /// <returns>Completion after the real root parser has rendered help without invoking the sentinel action.</returns>
    [Fact]
    public async Task LocalizedHelpKeepsTokensDefaultsAndDoesNotInvokeCapture()
    {
        var root = Program.BuildRootCommand(ExploreStrings.Create(
            CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var command = Assert.Single(root.Subcommands, static item => item.Name == "glb-render");
        command.SetAction((_, _) => Task.FromException<int>(
            new InvalidOperationException("Help must not invoke capture.")));
        var parsed = root.Parse(["glb-render", "input.glb"]);
        Assert.Empty(parsed.Errors);
        var size = Assert.IsType<Option<int>>(Assert.Single(command.Options, static item => item.Name == "-s"));
        var azimuth = Assert.IsType<Option<float>>(Assert.Single(command.Options, static item => item.Name == "--azimuth"));
        var elevation = Assert.IsType<Option<float>>(Assert.Single(command.Options, static item => item.Name == "--elevation"));
        Assert.Equal(512, parsed.GetValue(size));
        Assert.Equal(-90f, parsed.GetValue(azimuth));
        Assert.Equal(10f, parsed.GetValue(elevation));

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var help = root.Parse(["glb-render", "--help"]);
        Assert.Empty(help.Errors);
        Assert.Equal(0, await help.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = output,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
        var text = output.ToString();
        Assert.Contains("--azimuth", text, StringComparison.Ordinal);
        Assert.Contains("--elevation", text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Help.", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', text);
    }

    /// <summary>Formatted descriptions retain interpolation culture and nested command construction restores its catalog.</summary>
    /// <param name="cultureName">The numeric culture used by the former interpolated description.</param>
    /// <param name="expectedNumber">The independent expected representation of a fractional value.</param>
    [Theory]
    [InlineData("en-US", "1234.5")]
    [InlineData("fr-FR", "1234,5")]
    public void HelpFormattingPreservesNumericCultureAndNestedCatalog(string cultureName, string expectedNumber)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalCatalog = CliHelp.Catalog;
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        var pseudo = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            using (CliHelp.Use(pseudo))
            {
                var formatted = CliHelp.Format("CLI.Help.GlbRenderCommand.Create.cameraFovOption.Help", 1234.5f);
                Assert.Contains($"Vertical field of view in degrees (default {expectedNumber})", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.Same(pseudo, CliHelp.Catalog);
                _ = Program.BuildRootCommand(english);
                Assert.Same(pseudo, CliHelp.Catalog);
            }

            Assert.Same(originalCatalog, CliHelp.Catalog);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    /// <summary>Compares actual command metadata, including nested commands, with only display descriptions changed.</summary>
    /// <param name="english">The ordinary English command tree.</param>
    /// <param name="pseudo">The same factories using the pseudo-localized catalog.</param>
    private static void AssertLocalizedCommand(Command english, Command pseudo)
    {
        Assert.Equal(english.Name, pseudo.Name);
        Assert.Equal(english.Aliases, pseudo.Aliases);
        AssertLocalizedDescription(english.Description, pseudo.Description);
        Assert.Equal(english.Arguments.Count, pseudo.Arguments.Count);
        for (var index = 0; index < english.Arguments.Count; index++)
        {
            var original = english.Arguments[index];
            var localized = pseudo.Arguments[index];
            Assert.Equal(original.Name, localized.Name);
            Assert.Equal(original.Arity, localized.Arity);
            AssertLocalizedDescription(original.Description, localized.Description);
        }

        Assert.Equal(english.Options.Count, pseudo.Options.Count);
        for (var index = 0; index < english.Options.Count; index++)
        {
            var original = english.Options[index];
            var localized = pseudo.Options[index];
            Assert.Equal(original.Name, localized.Name);
            Assert.Equal(original.Aliases, localized.Aliases);
            Assert.Equal(original.Arity, localized.Arity);
            Assert.Equal(original.Required, localized.Required);
            if (original.Name is "--help" or "--version")
            {
                Assert.Equal(original.Description, localized.Description);
            }
            else
            {
                AssertLocalizedDescription(original.Description, localized.Description);
            }
        }

        Assert.Equal(english.Subcommands.Count, pseudo.Subcommands.Count);
        for (var index = 0; index < english.Subcommands.Count; index++)
        {
            AssertLocalizedCommand(english.Subcommands[index], pseudo.Subcommands[index]);
        }
    }

    /// <summary>Requires real catalog expansion while allowing metadata that never had a description.</summary>
    /// <param name="english">The original display value.</param>
    /// <param name="pseudo">The localized display value.</param>
    private static void AssertLocalizedDescription(string? english, string? pseudo)
    {
        if (string.IsNullOrEmpty(english))
        {
            Assert.Equal(english, pseudo);
            return;
        }

        Assert.NotEqual(english, pseudo);
        Assert.NotNull(pseudo);
        Assert.Contains(english, pseudo, StringComparison.Ordinal);
        Assert.Contains("~~~", pseudo, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Help.", pseudo, StringComparison.Ordinal);
    }
}
