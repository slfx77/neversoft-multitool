// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GameData;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>THPS2's skater builder, run on the retail build's own files.</summary>
public sealed class ThpsCreateSkaterTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>The executable's hue, override and weight tables are each found once, where the game reads them.</summary>
    [Fact]
    public void ExecutableTablesAreFoundOnce()
    {
        var kit = Load();
        Assert.Equal(ThpsCreateExecutableTables.HueCount, kit.Tables.Hues.Count);
        Assert.Equal(10, kit.Tables.BaseHueOverrides.Count);
        Assert.Equal([20, 20, 20], kit.Tables.WeightTables.Select(static table => table.Count));
        var (ordinary, child, head) = (kit.Tables.WeightTables[0], kit.Tables.WeightTables[1], kit.Tables.WeightTables[2]);
        Assert.True(ordinary[ThpsCreateSourceParts.Head] > 0);
        Assert.All(ordinary.Skip(16), static weight => Assert.Equal(0, weight));
        Assert.Equal(250, child[ThpsCreateSourceParts.Head]);
        Assert.Equal([ThpsCreateSourceParts.Head], Enumerable.Range(0, head.Count).Where(part => head[part] != 0));
    }

    /// <summary>
    ///     The three heads the game adds in code are read from the executable, in the order the pre-made skaters'
    ///     code-head ids use: each skater wearing one is named after its label.
    /// </summary>
    [Fact]
    public void CodeHeadsAreReadFromTheExecutable()
    {
        var kit = Load();
        Assert.Equal(
            [
                new ThpsCreateHead("slick", "connor_2.bmp", null, "connor", true, 2),
                new ThpsCreateHead("caphelmet", "hudson_2.bmp", "helmet_0.bmp", "hudson", true, 2),
                new ThpsCreateHead("afrowhite", "robert_2.bmp", null, "earl", true, 2)
            ],
            kit.CodeHeads!);
        Assert.All(kit.Premades.Where(static premade => premade.CodeHead is not null), premade =>
            Assert.Contains(kit.CodeHeads![premade.CodeHead!.Value].Label, premade.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>THPS3's and THPS4's executables name no cretex.bin head geometry, so they add no head in code.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85")]
    public void LaterGamesAddNoHeadInCode(string build, string executable)
    {
        var partsPath = paths.FindSampleFile(build, ThpsCreatePartsFile.FileName);
        var executablePath = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(partsPath is null || executablePath is null, $"{build} is unavailable.");
        var parts = Assert.IsType<ThpsCreateParts>(ThpsCreatePartsFile.Read(File.ReadAllBytes(partsPath!)));
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<ThpsCreateHead>>(
            ThpsCreateCodeHeads.Read(File.ReadAllBytes(executablePath!), parts)));
    }

    /// <summary>
    ///     A child build first takes the child table at weight 120, so at weight 100 (where the ordinary pass changes
    ///     nothing) every weighted head vertex is the ordinary build's widened and raised by 1000 + 2 · 250 per mille.
    /// </summary>
    [Fact]
    public void ChildBuildTakesTheChildTableFirst()
    {
        var kit = Load();
        var groups = new ThpsCreateGroups("default", "default", "default");
        var ordinary = ThpsCreateGeometryBuilder.Build(kit.Source, kit.SourceParts, groups, kit.Tables.WeightTables, 100, 0);
        var child = ThpsCreateGeometryBuilder.Build(kit.Source, kit.SourceParts, groups, kit.Tables.WeightTables, 100, 1);
        var head = ordinary.Parts.Single(static part => part.Source.BodyPart == ThpsCreateSourceParts.Head).Mesh;
        var childHead = child.Parts.Single(static part => part.Source.BodyPart == ThpsCreateSourceParts.Head).Mesh;
        var weighted = 0;
        for (var index = 0; index < head.VertexCount; index++)
        {
            var (vertex, built) = (head.Vertex(index), childHead.Vertex(index));
            if ((vertex.Type & 0x12) != 0)
            {
                Assert.Equal(vertex, built);
                continue;
            }

            Assert.Equal((vertex.X * 1500 / 1000, vertex.Y * 1500 / 1000, vertex.Z * 1500 / 1000),
                ((int)built.X, (int)built.Y, (int)built.Z));
            weighted++;
        }

        Assert.True(weighted > 0);
    }

    /// <summary>The default parts join seven waist and five neck seam vertices, as the game's stitching finds them.</summary>
    [Fact]
    public void DefaultPartsStitchTheirSeams()
    {
        var kit = Load();
        var geometry = ThpsCreateGeometryBuilder.Build(kit.Source, kit.SourceParts,
            new ThpsCreateGroups("default", "default", "default"), kit.Tables.WeightTables, 100, 0);

        Assert.Equal((7, 5), (geometry.WaistStitches, geometry.NeckStitches));
        Assert.Equal(ThpsCreateSourceParts.BodyParts,
            geometry.Parts.Select(static part => ThpsCreateSourceParts.BodyParts[part.Source.BodyPart]));
    }

    /// <summary>Every pre-made skater, the three with heads added in code included, assembles into a model whose stitches all resolve.</summary>
    [Fact]
    public void PremadesAssembleIntoModelsWhoseStitchesResolve()
    {
        var kit = Load();
        var assembled = 0;
        foreach (var premade in kit.Premades)
        {
            var skater = kit.Assemble(premade, "skater");
            var model = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(skater.Model));
            Assert.Equal(ThpsCreateSourceParts.BodyPartCount, model.Meshes.Count);
            Assert.True(model.IsSuperModel);
            Assert.All(model.Meshes, static mesh => Assert.Equal(0, mesh.StitchFailureCount));
            Assert.Equal(kit.Source.Textures.Hashes, model.TextureHashes);
            Assert.NotNull(PshFile.Parse(System.Text.Encoding.ASCII.GetBytes(skater.Header)));
            assembled++;
        }

        Assert.Equal(24, assembled);
    }

    /// <summary>
    ///     Each pre-made skater carries the build mode its record holds at +0x54: only the two children, Connor Jewett
    ///     and Hudson, hold mode 1, and the game draws them at 0xB54/0x1000 of full size.
    /// </summary>
    [Fact]
    public void PremadesCarryTheirBuildMode()
    {
        var kit = Load();
        var overlay = File.ReadAllBytes(paths.FindSampleFile(Thps2, ThpsCreatePremades.FileName)!);
        var first = overlay.AsSpan().IndexOf("Jeremy Andersen\0"u8);
        Assert.True(first >= 0);
        Assert.Equal(kit.Premades.Select((_, index) => BinaryPrimitives.ReadInt32LittleEndian(overlay.AsSpan(first + (index * 128) + 0x54))),
            kit.Premades.Select(static premade => premade.BuildMode));
        Assert.Equal(["Connor Jewett", "Hudson"], kit.Premades.Where(static premade => premade.BuildMode != 0)
            .Select(static premade => premade.Name));
        Assert.All(kit.Premades, premade => Assert.Equal(premade.BuildMode == 1 ? 0xB54 : 0x1000,
            kit.Assemble(premade, "skater").Scale));
    }

    private ThpsCreateKit Load()
    {
        var root = paths.SampleBuildsDir is { } builds ? Path.Combine(builds, paths.ResolveBuildName(Thps2)) : null;
        Assert.SkipWhen(root is null || !Directory.Exists(root), $"{Thps2} is unavailable.");
        return ThpsCreateKit.Load(root!, TestContext.Current.CancellationToken);
    }
}
