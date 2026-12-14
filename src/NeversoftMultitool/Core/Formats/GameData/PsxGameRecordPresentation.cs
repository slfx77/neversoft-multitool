// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Records;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Adapts authored PlayStation data to the Shared Records tree and detail sections.</summary>
/// <remarks>Built by the Data screen's Records page and by the records command, so both show the same tree.</remarks>
internal sealed class PsxGameRecordPresentation(IStringCatalog strings, PsxRecordAssetLinks? links = null)
{
    internal static string CategoryKey(string category) => "GameData.Category." + category;

    /// <summary>The Overview's decoded-record counts, in the order the Overview lists them.</summary>
    /// <param name="files">The decoded files.</param>
    /// <returns>Each category with its total over every file, zero counts included.</returns>
    internal static IReadOnlyList<(string Category, long Count)> DecodedCounts(IReadOnlyList<PsxGameRecordSource> files) =>
    [
        ("Levels", files.Sum(static file => (long)file.Levels.Count)),
        ("Skaters", files.Sum(static file => (long)file.Skaters.Count)),
        ("Cheats", files.Sum(static file => (long)file.Cheats.Count)),
        ("Bios", files.Sum(static file => (long)file.Bios.Count)),
        ("Tricks", files.Sum(static file => (long)file.Tricks.Count)),
        ("Gaps", files.Sum(static file => (long)file.Gaps.Count)),
        ("Movies", files.Sum(static file => (long)file.Movies.Count)),
        ("Text", files.Sum(static file => (long)file.GameText.Count)),
        ("Presets", files.Sum(static file => (long)file.Premades.Count)),
        ("CreateParts", files.Sum(static file => file.CreateParts is { } parts
            ? (long)parts.Heads.Count + parts.UpperBodies.Count + parts.LowerGeometries.Count + parts.LowerBodies.Count +
              parts.Socks.Count + parts.Shoes.Count
            : 0))
    ];

    internal IReadOnlyList<RecordNode> Build(IReadOnlyList<PsxGameRecordSource> files)
    {
        var levels = new List<RecordNode>();
        var skaters = new List<RecordNode>();
        var cheats = new List<RecordNode>();
        var bios = new List<RecordNode>();
        var tricks = new List<RecordNode>();
        var gaps = new List<RecordNode>();
        var movies = new List<RecordNode>();
        var text = new List<RecordNode>();
        var parts = new List<RecordNode>();
        var presets = new List<RecordNode>();
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            levels.AddRange(file.Levels.Select(level => Level(file, index, level)));
            skaters.AddRange(file.Skaters.Select(skater => Skater(file.Path, index, skater)));
            cheats.AddRange(file.Cheats.Select(cheat => Cheat(file.Path, index, cheat)));
            bios.AddRange(file.Bios.Select((bio, row) => Bio(file.Path, index, row, bio)));
            tricks.AddRange(file.Tricks.Select((trick, row) => Trick(file.Path, index, row, trick)));
            gaps.AddRange(file.Gaps.Select(gap => Gap(file.Path, index, gap)));
            movies.AddRange(file.Movies.Select(movie => Movie(file.Path, index, movie)));
            text.AddRange(file.GameText.Select((value, slot) => GameText(file.Path, index, slot, value)));
            presets.AddRange(file.Premades.Select((preset, row) => Preset(file.Path, index, row, preset)));
            if (file.CreateParts is { } choices)
            {
                parts.AddRange(Parts(file.Path, index, choices));
            }
        }

        return new[]
        {
            Family("Characters", Group("Skaters", skaters), Group("Bios", bios), Group("Presets", presets)),
            Family("Objects", Group("CreateParts", parts)),
            Family("Places", Group("Levels", levels)),
            Family("Moves", Group("Tricks", tricks)),
            Family("Rules", Group("Cheats", cheats)),
            Group("Gaps", gaps),
            Group("Movies", movies),
            Group("Text", text)
        }.Where(static row => row.Count > 0).ToArray();
    }

    private RecordNode Family(string key, params RecordNode[] groups) =>
        Group(key, groups.Where(static group => group.Count > 0).ToArray());

    private RecordNode Group(string key, IReadOnlyList<RecordNode> children) =>
        Group(key, key, children);

    private RecordNode Group(string key, string category, IReadOnlyList<RecordNode> children, string? path = null) =>
        new(key, strings.GetString(CategoryKey(category)))
        {
            Count = children.Sum(static child => child.Count ?? 1),
            Detail = path,
            KnownChildren = children
        };

    private RecordNode GameText(string path, int file, int slot, string value) =>
        Leaf("Text", file, slot, string.IsNullOrWhiteSpace(value) ? Label("BlankText") : value, path,
        [new RecordSection(Label("GameText"), [Number("Index", slot), Field("GameText", value)])]);

    private RecordNode Gap(string path, int file, ThpsPsxGap gap)
    {
        var fields = new List<RecordField> { Number("Index", gap.Slot), Number("GapId", gap.Id), Number("GapPoints", gap.Points) };
        Add(fields, "GapCategory", gap.Category);
        return Leaf("Gaps", file, gap.Slot, gap.Name, path, [new RecordSection(Label("Gap"), fields)]);
    }

    private RecordNode Level(PsxGameRecordSource file, int fileIndex, PsxLevelName level)
    {
        var fields = new List<RecordField>
        {
            Number("Index", level.Index), AssetField(file.Path, "Geometry", level.GeometryFile)
        };
        if (level.SkaterDetails is { } skater)
        {
            Add(fields, "Location", skater.Location);
            AddAsset(fields, file.Path, "Trigger", skater.TriggerFile);
            Add(fields, "SoundBank", skater.SoundBank);
            if (skater.Competition is { } competition)
            {
                fields.Add(Field("Competition", Label(competition ? "Yes" : "No")));
            }
            if (skater.Locked is { } locked)
            {
                fields.Add(Field("InitiallyLocked", Label(locked ? "Yes" : "No")));
            }
            if (skater.TapesToUnlock is { } tapes && tapes > 0)
            {
                fields.Add(Number("Tapes", tapes));
            }
            if (skater.MedalsToUnlock is { } requiredMedals && requiredMedals > 0)
            {
                fields.Add(Number("MedalsToUnlock", requiredMedals));
            }
            AddAsset(fields, file.Path, "MenuArtwork", skater.MenuArtwork);
            AddAsset(fields, file.Path, "AlternateArtwork", skater.AlternateArtwork);
        }
        var sections = new List<RecordSection> { new(Label("Level"), fields) };
        if (level.SkaterDetails?.MedalScores is { } medals)
        {
            sections.Add(new RecordSection(Label("MedalScores"),
                [Number("GoldScore", medals.Gold), Number("SilverScore", medals.Silver), Number("BronzeScore", medals.Bronze)]));
        }
        if ((uint)level.Index < (uint)file.Goals.Count)
        {
            var goals = file.Goals[level.Index].Where(static goal => !string.IsNullOrWhiteSpace(goal.Text))
                .Select(Goal).ToArray();
            if (goals.Length > 0)
            {
                sections.Add(new RecordSection(Label("Goals"), goals) { Count = goals.Length });
            }
        }
        return Leaf("Levels", fileIndex, level.Index, level.Name, file.Path, sections);
    }

    private RecordField Goal(ThpsPsxLevelGoal goal)
    {
        var fields = new List<RecordField> { Number("KindWord", goal.Kind), Number("ParameterWord", goal.Parameter) };
        Add(fields, "ParameterName", goal.ParameterName);
        if (goal.Cash is { } cash)
        {
            fields.Add(Number("Cash", cash));
        }
        return new RecordField(string.Empty, goal.Text) { Children = fields };
    }

    private RecordNode Movie(string path, int file, Thps3PsxMovie movie) =>
        Leaf("Movies", file, movie.Index, movie.Title ?? movie.Path, path,
        [
            new RecordSection(Label("Movie"),
            [
                Number("Index", movie.Index), AssetField(path, "MovieFile", movie.Path),
                Number("MovieWidth", movie.Width), Number("MovieHeight", movie.Height),
                Number("MovieEndFrame", movie.EndFrame),
                Field("MovieInSource", Label(movie.PresentInSource ? "Yes" : "No"))
            ])
        ]);

    private RecordNode Skater(string path, int file, ThpsPsxSkater skater)
    {
        var facts = new List<RecordField> { Number("Index", skater.Index) };
        if (skater.Models.Count > 0)
        {
            var models = skater.Models.Select(model => new RecordField(string.Empty, model)
            {
                LinkTarget = links?.Resolve(path, Path.HasExtension(model) ? model : model + ".psx")
            }).ToArray();
            facts.Add(Field("Models", string.Join(", ", skater.Models)) with
            {
                Children = models,
                IsExpandedByDefault = true
            });
        }
        Add(facts, "ShortName", skater.ShortName);
        AddAsset(facts, path, "Portrait", skater.Portrait);
        if (skater.Style is { } style)
        {
            facts.Add(Field("Style", Label(style.ToString())));
        }
        if (skater.Stance is { } stance)
        {
            facts.Add(Field("Stance", Label(stance.ToString())));
        }
        if (skater.AvailableAtStart is { } available)
        {
            facts.Add(Field("AvailableAtStart", Label(available ? "Yes" : "No")));
        }

        var sections = new List<RecordSection> { new(Label("Skater"), facts) };
        if (skater.Profile is { } profile)
        {
            sections.Add(new RecordSection(Label("Profile"),
            [
                Field("Age", profile.Age), Field("Born", profile.Born), Field("Hometown", profile.Hometown),
                Field("YearsPro", profile.YearsPro), Field("Stance", profile.Stance), Field("Height", profile.Height)
            ]));
        }
        if (skater.Bars is { } bars)
        {
            sections.Add(new RecordSection(Label("Stats"), Stats(bars)));
        }
        if (skater.Abilities.Count > 0)
        {
            sections.Add(new RecordSection(Label("Abilities"), skater.Abilities
                .Select((value, row) => Number(((ThpsPsxAbility)row).ToString(), value)).ToArray()));
        }
        if (skater.Decks.Count > 0)
        {
            sections.Add(new RecordSection(Label("Decks"), skater.Decks.Select(deck => Deck(path, deck)).ToArray())
            {
                Count = skater.Decks.Count
            });
        }
        if (skater.Biography.Count > 0)
        {
            sections.Add(new RecordSection(Label("Biography"), [new RecordField(string.Empty, string.Join('\n', skater.Biography))]));
        }
        return Leaf("Skaters", file, skater.Index, skater.Name, path, sections);
    }

    private RecordField Deck(string path, ThpsPsxSkaterDeck deck)
    {
        var facts = new List<RecordField> { AssetField(path, "Graphic", deck.Graphic) };
        if (deck.TapesToUnlock is { } tapes)
        {
            facts.Add(Number("Tapes", tapes));
        }
        if (deck.Bonus is { } bonus)
        {
            facts.AddRange(Stats(bonus));
        }
        return new RecordField(string.Empty, deck.Name) { Children = facts };
    }

    private IReadOnlyList<RecordField> Stats(ThpsPsxSkaterBars bars) =>
        [Number("Ollie", bars.Ollie), Number("Speed", bars.Speed), Number("Air", bars.Air), Number("Balance", bars.Balance)];

    private RecordNode Cheat(string path, int file, SpiderManPsxCheat cheat) =>
        Leaf("Cheats", file, cheat.Index, cheat.Code, path,
            [new RecordSection(Label("Cheat"), [Number("Index", cheat.Index), Field("Effect", cheat.Effect)])]);

    private RecordNode Bio(string path, int file, int row, SpiderManPsxBio bio) =>
        Leaf("Bios", file, row, bio.Id, path,
            [new RecordSection(Label(bio.Costume ? "Costume" : "Biography"), bio.Fields
                .Select(static field => new RecordField(field.Label, string.Join('\n', field.Lines))).ToArray())]);

    private RecordNode Trick(string path, int file, int row, TrickEntry trick)
    {
        var fields = new List<RecordField>();
        if (trick.PointValues.Count > 0)
        {
            fields.Add(Field("TrickPoints", string.Join(", ", trick.PointValues.Select(value => value.ToString("N0", strings.Culture)))));
        }
        fields.Add(Field("AnimationSlots", string.Join(", ", trick.AnimationIds)));
        fields.Add(Field("Complete", Label(trick.Terminated ? "Yes" : "No")));
        return Leaf("Tricks", file, row, trick.Name, path, [new RecordSection(Label("Trick"), fields)]);
    }

    private IReadOnlyList<RecordNode> Parts(string path, int file, ThpsCreateParts choices) =>
    [
        PartGroup("Heads", file, path, choices.Heads, head => head.Label, head => Fields(
            Field("GeometryGroup", head.Geometry), Field("FaceTexture", head.Face), Optional("TopTexture", head.Top),
            Field("Hidden", Label(head.Hidden ? "Yes" : "No")), Number("Tone", head.Tone))),
        PartGroup("Shirts", file, path, choices.UpperBodies, shirt => shirt.Label, shirt => Fields(
            Field("GeometryGroup", shirt.Geometry), Optional("LogoOf", shirt.LogoOf), Field("ChestTexture", shirt.Chest),
            Field("BicepTexture", shirt.Bicep), Optional("ForearmTexture", shirt.Forearm), Field("HandTexture", shirt.Hand))),
        PartGroup("LowerGeometries", file, path, choices.LowerGeometries, lower => lower.Geometry, lower => Fields(
            Field("SecondTexture", Label(lower.SecondTexture ? "Yes" : "No")))),
        PartGroup("LowerBodies", file, path, choices.LowerBodies, lower => lower.Label, lower => Fields(
            Field("GeometryGroup", lower.Geometry), Field("Texture", lower.Texture))),
        PartGroup("Socks", file, path, choices.Socks, sock => sock.Label, sock => Fields(Field("Texture", sock.Texture))),
        PartGroup("Shoes", file, path, choices.Shoes, shoe => shoe.Label, shoe => Fields(Field("Texture", shoe.Texture)))
    ];

    private RecordNode PartGroup<T>(string category, int file, string path, IReadOnlyList<T> choices,
        Func<T, string> name, Func<T, IReadOnlyList<RecordField>> fields) =>
        Group(string.Create(CultureInfo.InvariantCulture, $"CreateParts/{file}/{category}"), category,
            choices.Select((choice, index) => Leaf(category, file, index, name(choice), path,
                [new RecordSection(Label("Part"), [Number("Index", index), .. fields(choice)])])).ToArray(), path);

    private RecordNode Preset(string path, int file, int row, ThpsCreatePremade preset) =>
        Leaf("Presets", file, row, preset.Name, path,
        [
            new RecordSection(Label("Profile"),
            [
                Field("Hometown", preset.Hometown), Number("Age", preset.Age), Number("WeightPounds", preset.Weight),
                Field("Style", Label(preset.Style.ToString())), Field("Stance", Label(preset.Stance.ToString()))
            ]),
            new RecordSection(Label("Parts"), Fields(
                Optional("HeadIndex", preset.Head), Optional("CodeHeadIndex", preset.CodeHead), Number("ShirtIndex", preset.Torso),
                Optional("LogoIndex", preset.Logo), Number("LowerBodyIndex", preset.Legs),
                Number("SockIndex", preset.Socks), Number("ShoeIndex", preset.Shoes))),
            new RecordSection(Label("ColorChoices"),
            [
                Number("CapColor", preset.CapHue), Number("ShirtColor", preset.ShirtHue),
                Number("SleeveColor", preset.SleeveHue), Number("PantsColor", preset.PantsHue)
            ])
        ]);

    private static RecordNode Leaf(string category, int file, int index, string name, string path,
        IReadOnlyList<RecordSection> sections) =>
        new(string.Create(CultureInfo.InvariantCulture, $"{category}/{file}/{index}"), name)
        {
            Detail = path,
            Data = new RecordDocument(name, path, sections)
        };

    private string Label(string label) => strings.GetString("GameData.Field." + label);

    private RecordField Field(string label, string value) => new(Label(label), value);

    private RecordField AssetField(string recordPath, string label, string value) =>
        Field(label, value) with { LinkTarget = links?.Resolve(recordPath, value) };

    private void AddAsset(List<RecordField> fields, string recordPath, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields.Add(AssetField(recordPath, label, value));
        }
    }

    private RecordField Number(string label, long value) => Field(label, value.ToString(strings.Culture));

    private RecordField? Optional(string label, int? value) => value is { } number ? Number(label, number) : null;

    private RecordField? Optional(string label, string? value) => string.IsNullOrWhiteSpace(value) ? null : Field(label, value);

    private static RecordField[] Fields(params RecordField?[] fields) => fields.OfType<RecordField>().ToArray();

    private void Add(List<RecordField> fields, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields.Add(Field(label, value));
        }
    }
}
