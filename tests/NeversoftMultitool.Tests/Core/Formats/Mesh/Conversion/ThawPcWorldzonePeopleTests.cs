// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The people of the zones of American Wasteland's Windows version.</summary>
public sealed class ThawPcWorldzonePeopleTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";
    private const string Data = "Installed/program files/Aspyr Media, Inc/THAW/Game/data";

    [Fact]
    public void Compose_PutsThePeopleOfHollywoodWhereItsNodesHaveThem()
    {
        var start = Parse([]);
        var everyone = Parse(new() { [LevelNodes.ScriptedPeopleId] = true });

        Assert.Equal([(LevelNodes.PeopleId, true), (LevelNodes.ScriptedPeopleId, false)], start.VisibilityGroups
            .Where(static group => group.Id is LevelNodes.PeopleId or LevelNodes.ScriptedPeopleId)
            .Select(static group => (group.Id, group.IsEnabled)));

        // As many as in the PS2 version.
        Assert.Equal((16, 62), (People(start).Count, People(everyone).Count));
        Assert.Empty(People(Parse(new() { [LevelNodes.PeopleId] = false })));
    }

    [CorpusFact]
    public void Meet_BuildsEveryoneThatAZonePutsAnywhere()
    {
        var token = TestContext.Current.CancellationToken;
        var missing = new List<string>();
        var count = 0;
        foreach (var path in Directory.EnumerateFiles(Find("worlds/worldzones"), "z_??.pak.wpc", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var bytes = File.ReadAllBytes(path);
            var entries = PakArchive.GetTypedEntries(bytes);
            var people = Ps2WorldzonePeds.Read(bytes, entries, token);
            using var town = WorldzoneTown.TryOpen(new FileSystemAssetSource(path), new WorldzonePedFiles.Package(bytes, entries), token);
            if (town is null)
            {
                missing.Add($"{Path.GetFileName(path)}: no town for {people.Count}");
                continue;
            }

            foreach (var person in people)
            {
                count++;
                try
                {
                    if (town.Meet(person) is not { } figure)
                    {
                        missing.Add($"{Path.GetFileName(path)}: {Name(person.Name)} ({Name(person.Profile)})");
                    }
                    else
                    {
                        Assert.NotEmpty(town.Build(figure, "person", token).Meshes);
                    }
                }
                catch (InvalidDataException failure)
                {
                    missing.Add($"{Path.GetFileName(path)}: {Name(person.Name)} ({Name(person.Profile)}): {failure.Message}");
                }
            }
        }

        // The game defines no such profile, in the PS2 version either.
        Assert.Equal(
            ["z_bh.pak.wpc: Z_BH_TRG_G_Gap10_Pro (M_Ped_SkateClub)", "z_dt.pak.wpc: Z_DT_TRG_DT_Goal_Ped_TNT01 (M_Pro_Trujillo)"], missing);
        Assert.Equal(515, count);
    }

    [CorpusFact]
    public void ReadList_NamesTrianglesThatTheSkinHas()
    {
        var token = TestContext.Current.CancellationToken;
        var (skins, faces, lost) = (0, 0, 0);
        foreach (var path in Directory.EnumerateFiles(Find("."), "*.skin.wpc", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var file = File.ReadAllBytes(path);
            var list = ThawWpcFiles.ReadList(file).Faces;
            skins++;
            if (list.Length > 0)
            {
                faces += list.Length;
                var scene = ThawSceneFile.Parse(file);
                lost += list.Count(face => XbxSkinLayers.Of(scene, [face]).Hidden == 0);
            }
        }

        Assert.Equal((589, 6165, 0), (skins, faces, lost));
    }

    [Fact]
    public void ReadList_ReadsWhatIsBehindTheModel()
    {
        var skin = new byte[32 + 16 + 16 + 16];
        uint[] words = [16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x00FE1001, 6, 1, 16, 2, 0x00010024, 0x00230021, 0];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(skin.AsSpan(i * 4), words[i]);
        }

        var (removed, faces) = ThawWpcFiles.ReadList(skin);

        Assert.Equal(6u, removed);
        var face = Assert.Single(faces);
        Assert.Equal((2u, 1u), (face.Mask, face.MeshLoadOrder));
        Assert.Equal<ushort>([0x24, 0x23, 0x21], face.VertexIndices);
        Assert.Throws<InvalidDataException>(() => ThawWpcFiles.ReadList(skin.AsSpan(0, skin.Length - 4)));
    }

    [Fact]
    public void Of_TakesAHiddenFaceOutOfSingleTriangles()
    {
        // Two triangles, the second of which is hidden. Its corners have another order in the list.
        var scene = Square();

        var (all, none) = XbxSkinLayers.Of(scene, []);
        var (rest, hidden) = XbxSkinLayers.Of(scene, [new CasXboxPolyRemovalEntry(1, 3, (1 << 16) | 2)]);

        Assert.Equal((0, 1), (none, hidden));
        Assert.Equal([false, false, true, false, false, true], Drawn(all));
        Assert.Equal([false, false, true, false, false, false], Drawn(rest));

        // Every second triangle of a strip is turned, so its first two corners change places.
        Assert.Equal([0f, 1, 2, 1, 2, 3], all.MeshGroups[0].Meshes[0].Vertices.Select(static vertex => vertex.Position.X));

        static IEnumerable<bool> Drawn(NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene layers) =>
            layers.MeshGroups[0].Meshes[0].Vertices.Select(static vertex => !vertex.IsStripRestart);
    }

    private static NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene Square() => new()
    {
        Links = [],
        Materials = [new XbxMaterial { Checksum = 7, Passes = [new XbxPass()] }],
        Sectors =
        [
            new XbxSector
            {
                Checksum = 1,
                Meshes =
                [
                    new XbxMesh
                    {
                        MaterialChecksum = 7,
                        Vertices = [.. Enumerable.Range(0, 4).Select(static i => new XbxVertex { Position = new(i, i % 2, 0) })],
                        FaceIndices = [0, 1, 2, 2, 1, 3],
                        IsPreTriangulated = true
                    }
                ]
            }
        ]
    };

    private static List<ModelNode> People(ModelDocument document) =>
        document.Nodes.Where(static node => node.Name.StartsWith(LevelPeople.Prefix, StringComparison.Ordinal)).ToList();

    private static string Name(uint checksum) => NeversoftMultitool.Core.QbKey.QbKey.TryResolve(checksum) ?? $"0x{checksum:X8}";

    private ModelDocument Parse(Dictionary<string, bool> choices)
    {
        var source = new FileSystemAssetSource(Find("worlds/worldzones/Z_HO/z_ho.pak.wpc"));
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "zone",
            SourceKind = ModelSourceKind.XbxScene,
            VisibilityOverrides = choices,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private string Find(string place)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), Data, place);
        Assert.SkipUnless(Path.Exists(path), $"{place} is unavailable.");
        return path;
    }
}
