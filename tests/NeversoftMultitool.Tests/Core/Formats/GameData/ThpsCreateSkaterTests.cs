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
        Assert.Equal(20, kit.Tables.Weights.Count);
        Assert.True(kit.Tables.Weights[ThpsCreateSourceParts.Head] > 0);
        Assert.All(kit.Tables.Weights.Skip(16), static weight => Assert.Equal(0, weight));
    }

    /// <summary>The default parts join seven waist and five neck seam vertices, as the game's stitching finds them.</summary>
    [Fact]
    public void DefaultPartsStitchTheirSeams()
    {
        var kit = Load();
        var geometry = ThpsCreateGeometryBuilder.Build(kit.Source, kit.SourceParts,
            new ThpsCreateGroups("default", "default", "default"), kit.Tables.Weights, 100);

        Assert.Equal((7, 5), (geometry.WaistStitches, geometry.NeckStitches));
        Assert.Equal(ThpsCreateSourceParts.BodyParts,
            geometry.Parts.Select(static part => ThpsCreateSourceParts.BodyParts[part.Source.BodyPart]));
    }

    /// <summary>Every pre-made skater with a cretex.bin head assembles into a model whose stitches all resolve.</summary>
    [Fact]
    public void PremadesAssembleIntoModelsWhoseStitchesResolve()
    {
        var kit = Load();
        var assembled = 0;
        foreach (var premade in kit.Premades)
        {
            if (premade.Head is null)
            {
                Assert.Throws<ThpsCreateAssemblyException>(() => kit.Assemble(premade, "skater"));
                continue;
            }

            var skater = kit.Assemble(premade, "skater");
            var model = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(skater.Model));
            Assert.Equal(ThpsCreateSourceParts.BodyPartCount, model.Meshes.Count);
            Assert.True(model.IsSuperModel);
            Assert.All(model.Meshes, static mesh => Assert.Equal(0, mesh.StitchFailureCount));
            Assert.Equal(kit.Source.Textures.Hashes, model.TextureHashes);
            Assert.NotNull(PshFile.Parse(System.Text.Encoding.ASCII.GetBytes(skater.Header)));
            assembled++;
        }

        Assert.Equal(21, assembled);
    }

    /// <summary>
    ///     Every pre-made skater the builder assembles holds the ordinary build mode at +0x54; only the two children,
    ///     whose heads the game adds in code, hold mode 1.
    /// </summary>
    [Fact]
    public void AssembledPremadesUseTheOrdinaryBuildMode()
    {
        var kit = Load();
        var overlay = File.ReadAllBytes(paths.FindSampleFile(Thps2, ThpsCreatePremades.FileName)!);
        var first = overlay.AsSpan().IndexOf("Jeremy Andersen\0"u8);
        Assert.True(first >= 0);
        var modes = kit.Premades.Select((premade, index) =>
            (premade.Name, Assembled: premade.Head is not null,
                Mode: BinaryPrimitives.ReadInt32LittleEndian(overlay.AsSpan(first + (index * 128) + 0x54)))).ToList();
        Assert.All(modes.Where(static skater => skater.Assembled), static skater => Assert.Equal(0, skater.Mode));
        Assert.Equal(["Connor Jewett", "Hudson"], modes.Where(static skater => skater.Mode != 0).Select(static skater => skater.Name));
    }

    private ThpsCreateKit Load()
    {
        var root = paths.SampleBuildsDir is { } builds ? Path.Combine(builds, paths.ResolveBuildName(Thps2)) : null;
        Assert.SkipWhen(root is null || !Directory.Exists(root), $"{Thps2} is unavailable.");
        return ThpsCreateKit.Load(root!, TestContext.Current.CancellationToken);
    }
}
