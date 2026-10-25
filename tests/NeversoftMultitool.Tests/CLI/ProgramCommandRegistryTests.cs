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

        Assert.Equal(100, actualNames.Length);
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
}
