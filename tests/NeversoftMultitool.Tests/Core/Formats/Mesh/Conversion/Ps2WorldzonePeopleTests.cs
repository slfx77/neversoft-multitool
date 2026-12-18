// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzonePeopleTests(TestPaths paths)
{
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Project8 = "Tony Hawk's Project 8 (2006-9-22, PS2 - Final)";
    private const string ProvingGround = "Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)";

    [CorpusFact]
    public void Parse_PutsThePeopleOfHollywoodWhereItsNodesHaveThem()
    {
        var start = Parse(Wasteland, "z_ho", []);
        var everyone = Parse(Wasteland, "z_ho", new() { [LevelNodes.ScriptedPeopleId] = true });
        var nobody = Parse(Wasteland, "z_ho", new() { [LevelNodes.PeopleId] = false });

        Assert.Equal([(LevelNodes.PeopleId, true, true), (LevelNodes.ScriptedPeopleId, false, false)], Groups(start));
        Assert.Empty(People(nobody));
        Assert.Equal("16 people, 15 models, 14129 triangles", Describe(start));
        Assert.Equal("62 people, 45 models, 56839 triangles", Describe(everyone));
        Assert.All(People(everyone), node => Assert.NotNull(node.MeshIndex));
    }

    [CorpusFact]
    public void Parse_PutsTheSamePeopleInHollywoodWhenItIsReadFromDatapWad()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The game is not available");
        var wad = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Wasteland), "DATAP.WAD");
        Assert.SkipUnless(File.Exists(wad), "The game's DATAP.WAD is not available");
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using (backend.FileSystem)
        {
            var zone = Assert.Single(backend.Entries, static entry => entry.FullName == "worlds/worldzones/z_ho/z_ho.pak.ps2");
            var packed = Parse("z_ho", new ArchiveAssetSource(backend, zone), []);

            Assert.Equal(Describe(Parse(Wasteland, "z_ho", [])), Describe(packed));
        }
    }

    [CorpusFact]
    public void Read_FindsTheNodesOfHollywoodThatPutSomeoneThere()
    {
        var bytes = File.ReadAllBytes(Find(Wasteland, "z_ho"));
        var people = Ps2WorldzonePeds.Read(bytes, PakArchive.GetTypedEntries(bytes), TestContext.Current.CancellationToken);

        Assert.Equal((63, 8), (people.Count, people.Count(static person => person.Gates.CreatedAtStart)));
    }

    [CorpusTheory]
    [InlineData(Wasteland, "z_ho", 63)]
    [InlineData(Project8, "z_shops", 21)]
    [InlineData(ProvingGround, "z_fdr", 10)]
    public void Meet_BuildsEveryoneThatAZonePutsAnywhere(string build, string zone, int nodes)
    {
        var path = Find(build, zone);
        var token = TestContext.Current.CancellationToken;
        var bytes = File.ReadAllBytes(path);
        var entries = PakArchive.GetTypedEntries(bytes);
        using var town = WorldzoneTown.TryOpen(new FileSystemAssetSource(path), new WorldzonePedFiles.Package(bytes, entries), token);
        Assert.NotNull(town);

        var missing = new List<string>();
        var people = Ps2WorldzonePeds.Read(bytes, entries, token);
        Assert.Equal(nodes, people.Count);
        foreach (var person in people)
        {
            try
            {
                if (town.Meet(person) is { } figure)
                {
                    Assert.NotEmpty(town.Build(figure, "person", token).Meshes);
                }
                else
                {
                    missing.Add($"{Name(person.Name)} ({Name(person.Profile)})");
                }
            }
            catch (InvalidDataException failure)
            {
                missing.Add($"{Name(person.Name)} ({Name(person.Profile)}): {failure.Message}");
            }
        }

        Assert.Equal("", string.Join(" | ", missing));
    }

    private static string Name(uint checksum) => NeversoftMultitool.Core.QbKey.QbKey.TryResolve(checksum) ?? $"0x{checksum:X8}";

    private string Find(string build, string zone)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The game is not available");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), $"DATAP/worlds/worldzones/{zone}/{zone}.pak.ps2");
        Assert.SkipUnless(File.Exists(path), "The game is not available");
        return path;
    }

    private ModelDocument Parse(string build, string zone, Dictionary<string, bool> choices) =>
        Parse(zone, new FileSystemAssetSource(Find(build, zone)), choices);

    private static ModelDocument Parse(string zone, AssetSource source, Dictionary<string, bool> choices) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = zone + ".pak.ps2",
            OutputStem = zone,
            Source = source,
            SourceKind = ModelSourceKind.Ps2Worldzone,
            VisibilityOverrides = choices,
            CancellationToken = TestContext.Current.CancellationToken
        });

    private static IEnumerable<(string Id, bool Default, bool Enabled)> Groups(ModelDocument document) => document.VisibilityGroups
        .Where(static group => group.Id is LevelNodes.PeopleId or LevelNodes.ScriptedPeopleId)
        .Select(static group => (group.Id, group.DefaultEnabled, group.IsEnabled));

    private static List<ModelNode> People(ModelDocument document) =>
        document.Nodes.Where(static node => node.Name.StartsWith(LevelPeople.Prefix, StringComparison.Ordinal)).ToList();

    // How many stand there and how many models they share.
    private static string Describe(ModelDocument document)
    {
        var people = People(document);
        var meshes = people.Select(static node => node.MeshIndex).Distinct().Count();
        var triangles = people.Select(static node => node.MeshIndex!.Value).Distinct()
            .Sum(index => document.Meshes[index].Primitives.Sum(static primitive => primitive.Indices.Length / 3));
        return $"{people.Count} people, {meshes} models, {triangles} triangles";
    }
}
