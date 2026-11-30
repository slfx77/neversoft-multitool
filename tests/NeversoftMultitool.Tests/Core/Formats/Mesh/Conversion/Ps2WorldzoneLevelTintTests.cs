// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneLevelTintTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string ZonePath = "worlds/worldzones/z_sm/z_sm.pak.ps2";
    private const string Main = "tod_manager_system_main_params";

    [Theory]
    [InlineData(WorldzoneTimeOfDay.Day, 0x8081C805u)]
    [InlineData(WorldzoneTimeOfDay.All, 0x8081C805u)]
    [InlineData(WorldzoneTimeOfDay.Night, 0x800946FAu)]
    public void FollowsManifestPresetReferenceAndKeepsLevelColourSeparateFromAmbient(WorldzoneTimeOfDay time, uint colour)
    {
        var tint = Ps2WorldzoneLevelTint.Read(States(), Levels(), Manager(), time, TestContext.Current.CancellationToken);
        Assert.NotNull(tint);
        Assert.Equal(colour, tint.Colour);
        Assert.Equal(Key.HashLower("outdoor"), tint.LightGroup);
        Assert.Equal(Key.HashLower("indoor"), tint.ResetLightGroup);
        Assert.NotEqual(Key.HashLower("nolevellights"), tint.LightGroup);
        Assert.NotEqual(Key.HashLower("nolevellights"), tint.ResetLightGroup);
        Assert.Equal(0x81808080u, Ps2WorldzoneLevelTint.ResetColour);
    }

    [Fact]
    public void DoesNotUseAnUnselectedPresetOrInferMissingLevelChannelsFromAmbient()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Null(Read(States(), Levels(afternoon: "missing_state")));
        Assert.Null(Read(Globals(("selected_day", Structure(Field("ambient_red", Integer(200)),
            Field("lev_green", Integer(120)), Field("lev_blue", Integer(80))))), Levels()));
        Assert.Null(Ps2WorldzoneLevelTint.Read(States(), Levels(), Manager(), (WorldzoneTimeOfDay)99, token));

        Ps2WorldzoneLevelTint? Read(QbFile zone, QbFile levels) =>
            Ps2WorldzoneLevelTint.Read(zone, levels, Manager(), WorldzoneTimeOfDay.Day, token);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void RejectsOutOfRangeOriginalColourInsteadOfClamping(int red)
    {
        var zone = Globals(("selected_day", Colour(red, 20, 30)));
        Assert.Null(Ps2WorldzoneLevelTint.Read(zone, Levels(), Manager(), WorldzoneTimeOfDay.Day,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RejectsAmbiguousColourAndParameterDeclarations()
    {
        var token = TestContext.Current.CancellationToken;
        var duplicateColour = Globals(("selected_day", Structure(Field("lev_red", Integer(5)),
            Field("lev_green", Integer(20)), Field("lev_blue", Integer(30)), Field("lev_red", Integer(6)))));
        var duplicateState = Globals(("selected_day", Colour(5, 20, 30)), ("selected_day", Colour(6, 20, 30)));
        Assert.Null(Read(duplicateColour, Levels(), Manager()));
        Assert.Null(Read(duplicateState, Levels(), Manager()));
        var manager = Manager();
        manager.Tokens.AddRange(Manager().Tokens);
        Assert.Null(Read(States(), Levels(), manager));
        Assert.Null(Read(States(), Levels(systems: [MainSystem(), MainSystem()]), Manager()));
        Assert.Null(Read(States(), Levels(systems: [MainSystem(Field("level_light_update_params",
            Structure(Field("light_group", Name("indoor")))))]), Manager()));
        Assert.Null(Read(States(), Levels(systems: [MainSystem([Name("another_parameter_block")])]), Manager()));

        Ps2WorldzoneLevelTint? Read(QbFile zone, QbFile levels, QbFile parameters) =>
            Ps2WorldzoneLevelTint.Read(zone, levels, parameters, WorldzoneTimeOfDay.Day, token);
    }

    [Fact]
    public void DoesNotEnableInactiveWrongZoneOrUnauditedLightGroupPolicies()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Null(Read(Levels(active: 0), Manager()));
        Assert.Null(Read(Levels(zoneName: "Z_LV"), Manager()));
        Assert.Null(Read(Levels(), Manager(include: "nolevellights")));
        Assert.Null(Read(Levels(), Manager(reset: "outdoor")));
        Assert.Null(Read(Levels(), Manager(state: "tod_sky_scene")));
        Assert.Null(Read(Levels(systems: [Structure(NameField("afternoon", "selected_day"))]), Manager()));

        Ps2WorldzoneLevelTint? Read(QbFile levels, QbFile manager) =>
            Ps2WorldzoneLevelTint.Read(States(), levels, manager, WorldzoneTimeOfDay.Day, token);
    }

    [Fact]
    public void CancellationAndDetachedSourcesCannotPublishATint()
    {
        var source = new BufferedAssetSource(ZonePath, "z_sm.pak.ps2", []);
        Assert.Null(Ps2WorldzoneLevelTint.TryRead(source, [], WorldzoneTimeOfDay.Day, TestContext.Current.CancellationToken));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            Ps2WorldzoneLevelTint.TryRead(source, [], WorldzoneTimeOfDay.Day, stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.Throws<OperationCanceledException>(() =>
            Ps2WorldzoneLevelTint.Read(States(), Levels(), Manager(), WorldzoneTimeOfDay.Day, stop.Token));
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalSantaMonicaResolvesItsOwnPresetAndUpdateGroups(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW PS2 install unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var data = Path.Combine(root, "DATAP");
        var wad = Path.Combine(root, "DATAP.WAD");
        if (packed)
        {
            Assert.SkipUnless(File.Exists(wad) && File.Exists(Path.Combine(root, "DATAP.HED")),
                "Original THAW PS2 WAD and HED unavailable.");
            var backend = ArchiveAssetBackend.TryOpen(wad);
            Assert.NotNull(backend);
            using (backend.FileSystem)
            {
                var member = Assert.Single(backend.Entries, entry => entry.FullName == ZonePath);
                Verify(new ArchiveAssetSource(backend, member));
            }
        }
        else
        {
            Assert.SkipUnless(File.Exists(Path.Combine(data, ZonePath)) &&
                File.Exists(Path.Combine(data, "pak/qb.pak.ps2")) && File.Exists(Path.Combine(data, "pak/qb.pab.ps2")),
                "Original THAW PS2 zone and split script package unavailable.");
            Verify(new FileSystemAssetSource(Path.Combine(data, ZonePath)));
        }

        static void Verify(AssetSource source)
        {
            var bytes = source.ReadBytes();
            foreach (var (time, colour) in new[]
                     {
                         (WorldzoneTimeOfDay.Day, 0x807D8291u),
                         (WorldzoneTimeOfDay.Night, 0x8046413Cu)
                     })
            {
                var tint = Ps2WorldzoneLevelTint.TryRead(source, bytes, time, TestContext.Current.CancellationToken);
                Assert.NotNull(tint);
                Assert.Equal(colour, tint.Colour);
                var fog = Assert.IsType<Ps2WorldzoneFog>(tint.Fog);
                Assert.Equal(time == WorldzoneTimeOfDay.Day ? 0x846069u : 0x161005u, fog.Rgb);
                Assert.Equal(time == WorldzoneTimeOfDay.Day ? 803f : 680f, fog.Distance);
                Assert.Equal((time == WorldzoneTimeOfDay.Day ? 60 : 63) / 128f, fog.EffectiveAlpha);
                Assert.Equal(Key.HashLower("outdoor"), tint.LightGroup);
                Assert.Equal(Key.HashLower("indoor"), tint.ResetLightGroup);
            }
        }
    }

    private static QbFile States() => Globals(("selected_day", Colour(5, 200, 129)),
        ("selected_night", Colour(250, 70, 9)), ("z_sm_tod_afternoon", Colour(1, 2, 3)));

    private static QbToken[] Colour(int r, int g, int b) => Structure(Field("lev_red", Integer(r)),
        Field("lev_green", Integer(g)), Field("lev_blue", Integer(b)), Field("ambient_red", Integer(251)),
        Field("ambient_green", Integer(252)), Field("ambient_blue", Integer(253)));

    private static QbFile Levels(int active = 1, string zoneName = "Z_SM", string afternoon = "selected_day",
        QbToken[][]? systems = null) => Globals(("Level_Z_SM", Structure(NameField("structure_name", "Level_Z_SM"),
        Field("level", new QbToken { Type = T.String, StringValue = zoneName }),
        Field("tod_manager_params", Structure(Field("active", Integer(active)),
            Field("systems", Array(systems ?? [MainSystem(afternoon: afternoon)])))))));

    private static QbToken[] MainSystem(QbToken[]? extra = null, string afternoon = "selected_day") =>
        Structure([Name(Main)], NameField("afternoon", afternoon), NameField("night", "selected_night"), extra ?? []);

    private static QbFile Manager(string include = "outdoor", string reset = "indoor", string state = "tod_main_scene") =>
        Globals((Main, Structure(NameField("global_effects_state_id", state),
            Field("transition_length", Integer(90000)), Field("level_light_update_params", Structure(
                Field("parts", Integer(8)), Field("wait_frames", Integer(3)),
                NameField("light_group", include), NameField("reset_light_group", reset))))));

    private static QbFile Globals(params (string Name, QbToken[] Value)[] globals)
    {
        var tokens = new List<QbToken>();
        foreach (var (name, value) in globals)
        {
            tokens.AddRange(Field(name, value));
            tokens.Add(new QbToken { Type = T.EndOfLine });
        }
        return new QbFile { FileName = "literal.qb.ps2", Tokens = tokens };
    }

    private static QbToken[] Structure(params QbToken[][] fields) =>
        [new() { Type = T.StartStruct }, .. fields.SelectMany(static field => field), new() { Type = T.EndStruct }];

    private static QbToken[] Array(params QbToken[][] values) =>
        [new() { Type = T.StartArray }, .. values.SelectMany(static value => value), new() { Type = T.EndArray }];

    private static QbToken[] Field(string name, params QbToken[] value) =>
        [Name(name), new() { Type = T.Equals }, .. value];

    private static QbToken[] NameField(string name, string value) => Field(name, Name(value));
    private static QbToken Name(string name) => new() { Type = T.Name, NameChecksum = Key.HashLower(name) };
    private static QbToken Integer(int value) => new() { Type = T.Integer, IntValue = value };
}
