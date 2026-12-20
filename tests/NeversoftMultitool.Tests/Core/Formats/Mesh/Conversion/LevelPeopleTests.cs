// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using NeversoftMultitool.Tests.Helpers;
using static NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The people and animals that the nodes of a level place.</summary>
public sealed class LevelPeopleTests(TestPaths paths)
{
    private const string Pro4 = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private const string Underground = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";

    private const string Pro4Windows = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";
    private const string Underground2Windows = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
    private const string Underground2Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";

    private static readonly string[] LevelKinds = ["*.geom.ps2", "*scn.dat", "*.scn.xbx"];

    private const string Nodes = """
        NodeArray = [
        { Name = Dog Class = Pedestrian CreatedAtStart Model = "Animals\anl_dog\anl_dog.skin" SkeletonName = dog AnimName = animload_dog }
        { Name = Man Class = Pedestrian Model = "Peds\any.skin" Profile = random_male_profile SkeletonName = human AnimName = animload_human
        Extra_Anims = animload_old Extra_Anims = animload_new defaultAnimName = Sit TriggerScript = ManScript Pos = (10,0,5) }
        { Name = Car Class = Vehicle CreatedAtStart AbsentInNetGames }
        ]
        """;

    [Fact]
    public void ANodeSaysWhoTheyAreAndWhatTheyDo()
    {
        var nodes = LevelNodes.Read(QbSource.Read(Nodes), "test", false, null)!;

        Assert.Empty(nodes.Models);
        Assert.Collection(nodes.People,
            dog => Assert.Equal((HashLower("Dog"), "Animals/anl_dog/anl_dog.skin", null, HashLower("dog"), null, null),
                (dog.Key, dog.Skin, dog.Profile, dog.Skeleton, dog.DefaultClip, dog.Script)),
            man => Assert.Equal((HashLower("Man"), null, HashLower("random_male_profile"), HashLower("human"), HashLower("Sit"), HashLower("ManScript")),
                (man.Key, man.Skin, man.Profile, man.Skeleton, man.DefaultClip, man.Script)));
        Assert.Equal([HashLower("animload_human"), HashLower("animload_new")], nodes.People[1].Clips);
        Assert.Equal(new Vector3(10, 0, 5), nodes.People[1].Place.Translation);
        Assert.Equal([true, false], nodes.People.Select(person => nodes.IsThere(person.Gates)));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ANameIsThereWhenItsNodeIs(bool isNetworkLevel, bool isCarThere)
    {
        var nodes = LevelNodes.Read(QbSource.Read(Nodes), "test", isNetworkLevel, null)!;

        Assert.Equal((true, false, isCarThere), (nodes.HasAtStart(HashLower("Dog")), nodes.HasAtStart(HashLower("Man")), nodes.HasAtStart(HashLower("Car"))));
    }

    /// <summary>Everyone in New Jersey stands or walks on the ground, so the lowest point of each is at their feet.</summary>
    [Fact]
    public void TheyStandWhereTheirNodesAre()
    {
        var (document, nodes) = Place(Underground, "NJ.geom.ps2", null);

        var people = nodes.People.Where(person => nodes.IsThere(person.Gates)).ToDictionary(static person => LevelPeople.Prefix + person.Name);
        Assert.Equal(18, people.Count);
        Assert.Equal(people.Keys.Order(), document.Nodes.Select(static node => node.Name).Order());
        Assert.Empty(document.Skeletons);
        Assert.All(document.Nodes, node =>
        {
            Assert.Equal(people[node.Name].Place.Translation, node.Transform.Translation);
            var heights = document.Meshes[node.MeshIndex!.Value].Primitives.SelectMany(static part => part.Vertices)
                .Select(static vertex => vertex.Position.Y).ToArray();
            Assert.InRange(heights.Min(), -4, 4);
            Assert.InRange(heights.Max(), 55, 85);
        });
    }

    [Fact]
    public void SwitchesHideThemOrShowThoseOfTheGoalsToo()
    {
        var (_, nodes) = Place(Underground, "NJ.geom.ps2", null);
        var (hidden, _) = Place(Underground, "NJ.geom.ps2", LevelNodes.PeopleId, false);
        var (all, _) = Place(Underground, "NJ.geom.ps2", LevelNodes.ScriptedPeopleId);

        Assert.Empty(hidden.Nodes);
        Assert.Equal([(LevelNodes.PeopleId, true, false), (LevelNodes.ScriptedPeopleId, false, false)],
            hidden.VisibilityGroups.Select(static group => (group.Id, group.DefaultEnabled, group.IsEnabled)));
        Assert.Equal([true, true], all.VisibilityGroups.Select(static group => group.IsEnabled));
        Assert.InRange(all.Nodes.Count, 19, nodes.People.Count);
    }

    [Fact]
    public void AnimalsOfOneKindShareTheirModels()
    {
        var (document, _) = Place(Underground2, "be.geom.ps2", null);

        var pigeons = document.Nodes.Where(static node => node.Name.Contains("Pigeon", StringComparison.Ordinal)).ToArray();
        Assert.Equal(21, pigeons.Length);
        Assert.InRange(pigeons.Select(static node => node.MeshIndex).Distinct().Count(), 1, 12);
        Assert.All(pigeons, node => Assert.Equal(LevelPeople.Prefix + "anl_pigeon", document.Meshes[node.MeshIndex!.Value].Name, ignoreCase: true));
    }

    /// <summary>The consoles have files of their own for the same people. All are in the same pose at the same place.</summary>
    [Theory]
    [InlineData(Pro4, "alc.geom.ps2", Pro4Windows, "alcscn.dat")]
    [InlineData(Underground2, "bo.geom.ps2", Underground2Windows, "BO.scn.xbx")]
    [InlineData(Underground2, "bo.geom.ps2", Underground2Xbox, "BO.scn.xbx")]
    public void TheSamePeopleAreInTheOtherConsolesLevel(string build, string name, string otherBuild, string otherName)
    {
        var expected = Figures(Place(build, name, null).Document);

        var figures = Figures(Place(otherBuild, otherName, null).Document);

        Assert.NotEmpty(figures);
        Assert.Equal(expected.Select(static figure => figure.Name), figures.Select(static figure => figure.Name));
        Assert.All(figures.Zip(expected), static pair =>
        {
            Assert.True(Vector3.Distance(pair.First.Low, pair.Second.Low) < 0.5f && Vector3.Distance(pair.First.High, pair.Second.High) < 0.5f,
                $"{pair.First} and {pair.Second}");
        });
    }

    /// <summary>
    ///     Everyone can be built. Those who are not to be seen hide at the start, or stand in a level that is left over from the
    ///     game before and have animations or parts that their own game lacks.
    /// </summary>
    [CorpusTheory]
    [InlineData(Pro4, 271, 7)]
    [InlineData(Underground, 228, 29)]
    [InlineData(Underground2, 501, 2)]
    [InlineData(Pro4Windows, 271, 7)]
    [InlineData(Underground2Windows, 501, 2)]
    [InlineData(Underground2Xbox, 501, 2)]
    public void EveryoneOfAGameCanBeBuilt(string build, int seen, int unseen)
    {
        var levels = LevelKinds.SelectMany(kind => paths.FindSampleFiles(build, kind))
            .Where(static scene => !Path.GetFileName(scene).Contains("_net", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.SkipWhen(levels.Length == 0, "The game is not available");
        var (built, hidden) = (0, 0);
        foreach (var scene in levels)
        {
            var nodes = LevelNodes.TryRead(new FileSystemAssetSource(scene), null, TestContext.Current.CancellationToken);
            if (nodes is not { People.Count: > 0 } ||
                Town.TryOpen(new FileSystemAssetSource(scene), nodes.HasAtStart, TestContext.Current.CancellationToken) is not { } town)
            {
                continue;
            }

            foreach (var person in nodes.People.Where(person => nodes.IsThere(person.Gates)))
            {
                if (town.Meet(person) is not { } figure)
                {
                    hidden++;
                    continue;
                }

                var model = town.Build(figure, person.Name, TestContext.Current.CancellationToken);
                Assert.True(model.TriangleCount > 0 && model.Skeletons.Count == 0, $"{scene}: {person.Name}");
                built++;
            }
        }

        Assert.Equal((seen, unseen), (built, hidden));
    }

    private static (string Name, Vector3 Low, Vector3 High)[] Figures(ModelDocument document) =>
    [
        .. document.Nodes.Select(node =>
        {
            var corners = document.Meshes[node.MeshIndex!.Value].Primitives.SelectMany(static part => part.Vertices)
                .Select(corner => Vector3.Transform(corner.Position, node.Transform)).ToArray();
            return (node.Name, corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
        }).OrderBy(static figure => figure.Name, StringComparer.Ordinal)
    ];

    private (ModelDocument Document, LevelNodes Nodes) Place(string build, string name, string? choice, bool isShown = true)
    {
        var path = paths.FindSampleFiles(build, name).FirstOrDefault();
        Assert.SkipWhen(path is null, "The game is not available");
        var level = new FileSystemAssetSource(path);
        var nodes = LevelNodes.TryRead(level, choice is null ? null : new Dictionary<string, bool> { [choice] = isShown },
            TestContext.Current.CancellationToken);
        var document = new ModelDocument { Name = "level", SourceKind = ModelSourceKind.Ps2Geom };
        LevelPeople.Append(document, nodes!, level, TestContext.Current.CancellationToken);
        return (document, nodes!);
    }
}
