// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Saves;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skaters on the discs of Underground, Underground 2 and American Wasteland, built from their editors.</summary>
public sealed class ThugSkaterKitTests(TestPaths paths)
{
    private const string Underground = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The part files, the triangles that are left, and the faces that clothes hide.</summary>
    [Theory]
    [InlineData(Underground, "SKATE5", "Steve", 9, 4040, 2322)]
    [InlineData(Underground2, "DATAP", "Chris", 13, 4846, 886)]
    [InlineData(Underground2, "DATAP", "Trisha", 11, 5205, 210)]
    [InlineData(Wasteland, "DATAP", "Chris", 12, 4783, 191)]
    [InlineData(Wasteland, "DATAP", "Trisha", 10, 4313, 434)]
    public void AReadyMadeSkaterIsAssembled(string build, string folder, string name, int parts, int triangles, int hidden)
    {
        var kit = Load(build, folder);

        var model = kit.Compose(ThugSkaterKit.Read(kit.Skaters.First(skater => skater.Name == name)), "skater", Token);

        Assert.Equal((parts, triangles, hidden), (model.Parts, model.Document.TriangleCount, model.Hidden));
        Assert.Single(model.Document.Skeletons);
        Assert.Single(model.Document.Animations);
    }

    /// <summary>A career save keeps the player's skater three structs deep. This one made here holds a secret skater.</summary>
    [Fact]
    public void ASaveHoldsASkater()
    {
        var kit = Load(Underground2, "DATAP");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.sav");
        try
        {
            File.WriteAllBytes(path, SaveBuilder.Save(1, SaveBuilder.Struct(), Nest("customskater", Nest("custom", Nest("appearance",
                Nest("ped_body", Choice("shrek")))))));

            var (mode, skater) = Assert.Single(kit.ReadSave(path));

            Assert.Null(mode);
            Assert.Null(skater.Graphic);
            Assert.Equal(1, kit.Compose(skater, "skater", Token).Parts);
        }
        finally
        {
            File.Delete(path);
        }

    }

    /// <summary>American Wasteland keeps a skater for each of its two modes, and the player's graphic with the skater.</summary>
    [Fact]
    public void ASaveOfAmericanWastelandHoldsTwoSkaters()
    {
        var data = QbStructBuffer.Parse(Nest("customskater", SaveBuilder.Struct(
            Skater("custom_story", "hawk"), Skater("custom_classic", "alva"))));

        var skaters = ThugSavedSkater.Read(data);

        Assert.Equal([ThugSavedSkater.GameMode.Classic, ThugSavedSkater.GameMode.Story], skaters.Select(skater => skater.Mode!.Value));
        Assert.Equal([SaveBuilder.Key("alva"), SaveBuilder.Key("hawk")],
            skaters.Select(skater => skater.Appearance.Slot(SaveBuilder.Key("body"))!.Value("desc_id")!));

        static byte[] Skater(string place, string body) =>
            SaveBuilder.Field(10, place, Nest("appearance", Nest("body", Choice(body))));
    }

    /// <summary>Every skater the games offer: the ready-made ones, their own, and the secret ones.</summary>
    [CorpusTheory]
    [InlineData(Underground, "SKATE5", 20, 66, 279, 198916, 42656)]
    [InlineData(Underground2, "DATAP", 19, 105, 380, 259941, 15495)]
    [InlineData(Wasteland, "DATAP", 8, 55, 212, 136593, 3145)]
    public void EverySkaterIsAssembled(string build, string folder, int readyMade, int all, int parts, int triangles, int hidden)
    {
        var kit = Load(build, folder);

        var models = kit.Skaters.Select(skater => kit.Compose(ThugSkaterKit.Read(skater), "skater", Token)).ToArray();

        Assert.Equal((readyMade, all, parts, triangles, hidden), (kit.Skaters.Count(skater => skater.IsReadyMade), models.Length,
            models.Sum(model => model.Parts), models.Sum(model => model.Document.TriangleCount), models.Sum(model => model.Hidden)));
    }

    /// <summary>
    ///     Underground 2 stores the faces that clothes hide as file positions in the compiled part. Each one must be the slot that
    ///     draws a triangle of the source part, or the translation refuses the file.
    /// </summary>
    [CorpusFact]
    public void EveryHiddenFaceOfUnderground2IsInTheSourcePart()
    {
        var root = Folder(Underground2, "DATAP");
        int files = 0, records = 0;
        foreach (var sidecar in Directory.EnumerateFiles(root, "*.cas.ps2", SearchOption.AllDirectories))
        {
            var stem = sidecar[..^".cas.ps2".Length];
            if (!File.Exists(stem + ".iskin.ps2") || !File.Exists(stem + ".skin.ps2"))
            {
                continue;
            }

            var hidden = CasPolyRemovalFile.Parse(File.ReadAllBytes(sidecar), CasPolyRemovalPlatform.Ps2);
            var found = Thug2CompiledSkin.Renumber(hidden, File.ReadAllBytes(stem + ".skin.ps2"),
                Ps2SceneFile.Parse(File.ReadAllBytes(stem + ".iskin.ps2")));
            Assert.True(found.Entries.Length >= hidden.Entries.Length);
            files++;
            records += hidden.Entries.Length;
        }

        Assert.Equal((739, 14391), (files, records));
    }

    private static byte[] Nest(string name, byte[] fields) => SaveBuilder.Struct(SaveBuilder.Field(10, name, fields));

    private static byte[] Choice(string name) => SaveBuilder.Struct(SaveBuilder.Field(13, "desc_id", SaveBuilder.Word(SaveBuilder.Key(name))));

    private ThugSkaterKit Load(string build, string folder)
    {
        var kit = ThugSkaterKit.TryLoad(Folder(build, folder), Token);
        Assert.NotNull(kit);
        return kit;
    }

    private string Folder(string build, string folder)
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), folder);
        Assert.SkipUnless(Directory.Exists(data), $"{build} is unavailable.");
        return data;
    }
}
