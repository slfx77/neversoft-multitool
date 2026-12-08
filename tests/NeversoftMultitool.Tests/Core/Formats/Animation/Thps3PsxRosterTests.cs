// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class Thps3PsxRosterTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";

    [Fact]
    public void ExplicitRootAndCdModelsRequireTheirOwnCompanionsWhileFolderPrefersCd()
    {
        var row = new ThpsPsxRoster.Entry(0, 0, "Tony Hawk", "hawk2.psx", "hawk2_l.psx", "hawk2b.psx",
            "s2dBi01a.bmp", 0, 49) { Game = ThpsPsxRoster.Release.Thps3 };
        var root = Directory.CreateTempSubdirectory("nmt-psx-outfit-");
        try
        {
            var cd = root.CreateSubdirectory("CD");
            var other = root.CreateSubdirectory("other");
            foreach (var folder in new[] { root, cd, other })
            {
                foreach (var file in new[] { row.GameplayFile, "hawk2.psh", "anims_fe.psx", "anims_fe.psh" })
                    File.WriteAllBytes(Path.Combine(folder.FullName, file), [1]);
            }
            File.WriteAllBytes(Path.Combine(cd.FullName, row.DefaultDeckTexture), [1]);
            var rootModel = Path.Combine(root.FullName, row.GameplayFile);
            var cdModel = Path.Combine(cd.FullName, row.GameplayFile);
            Assert.False(ThpsPsxInstall.IsLooseMember(root.FullName, rootModel, row));
            Assert.True(ThpsPsxInstall.IsLooseMember(root.FullName, cdModel, row));
            File.WriteAllBytes(Path.Combine(root.FullName, row.DefaultDeckTexture), [1]);
            File.WriteAllBytes(Path.Combine(other.FullName, row.DefaultDeckTexture), [1]);
            Assert.True(ThpsPsxInstall.IsLooseMember(root.FullName, rootModel, row));
            Assert.True(ThpsPsxInstall.IsLooseMember(root.FullName, cdModel, row));
            Assert.False(ThpsPsxInstall.IsLooseMember(root.FullName, Path.Combine(other.FullName, row.GameplayFile), row));
            Assert.Equal(cdModel, ThpsPsxInstall.FindLoose(root.FullName, row));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [CorpusFact]
    public void OriginalTableResolvesFifteenNamedOutfitsFromLooseAndDisc()
    {
        var exe = FindExecutable();
        var install = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(exe, ThpsPsxInstall.FindExecutable(install));
        var table = ThpsPsxInstall.ReadRoster(exe, token);
        Assert.Equal(["Tony Hawk", "Steve Caballero", "Kareem Campbell", "Rune Glifberg", "Eric Koston",
            "Bucky Lasek", "Rodney Mullen", "Chad Muska", "Andrew Reynolds", "Geoff Rowley", "Elissa Steamer",
            "Jamie Thomas", "Bam Margera", "Officer Dick", "Wolverine"], table.Select(row => row.Name));
        Assert.Equal(Enumerable.Range(0, 13).Concat([16, 17]), table.Select(row => row.Index));
        var bytes = File.ReadAllBytes(exe);
        Assert.Empty(ThpsPsxRoster.Read(bytes, ThpsPsxRoster.Thps2ExecutableName));
        // A saved or substituted body name does not make a player-created slot a stock skater.
        var custom = 0xA829C + 13 * 0x154;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(custom), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0xA829C)));
        Assert.Equal(table, ThpsPsxRoster.Read(bytes));
        var wad = FileSystemAssetSource.FindRelativeFile(install, ThpsPsxInstall.DiscName);
        Assert.SkipWhen(wad is null, "THPS3 PlayStation disc WAD is unavailable.");
        var archive = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        foreach (var row in table)
        {
            Assert.Equal(ThpsPsxRoster.Release.Thps3, row.Game);
            Assert.Equal(0xA829C + row.Index * 0x154, row.RecordOffset);
            Assert.Equal(row.GameplayFile, Path.GetFileName(ThpsPsxInstall.FindLoose(install, row)), ignoreCase: true);
            var member = ThpsPsxInstall.FindMember(archive, row);
            Assert.NotNull(member);
            Assert.Equal(row.GameplayFile, member.Entry.FullName, ignoreCase: true);
            var expected = row.Index switch { 10 => (1, 46), 17 => (2, 64), _ => (0, 49) };
            Assert.Equal(expected, (row.SelectSlot, row.SelectFrames));
        }
    }

    [Theory]
    [InlineData("bam.psx", false, 555, 10, 49, 0x3FB86DC4u, 115)]
    [InlineData("secret2.psx", true, 593, 15, 64, 0xD41352C2u, 90)]
    public void NamedOutfitKeepsSelectedDeckPoseAndFrontFacingCameras(string body, bool useDisc, int triangles,
        int textures, int frames, uint boardTexture, int expectedGray)
    {
        var exe = FindExecutable();
        var install = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(ThpsPsxInstall.ReadRoster(exe, token), entry => entry.GameplayFile == body);
        var archive = useDisc && FileSystemAssetSource.FindRelativeFile(install, ThpsPsxInstall.DiscName) is { } wad
            ? ArchiveAssetBackend.TryOpen(wad) : null;
        using var owner = archive?.FileSystem;
        if (useDisc) Assert.NotNull(archive);
        var source = useDisc ? (AssetSource?)ThpsPsxInstall.FindMember(archive, row)
            : new FileSystemAssetSource(ThpsPsxInstall.FindLoose(install, row)!);
        Assert.NotNull(source);
        var doc = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = body, OutputStem = row.Name, SourceKind = ModelSourceKind.Psx,
            PsxSkater = row, CancellationToken = token
        });
        Assert.Equal(triangles, doc.TriangleCount);
        Assert.Equal(textures, doc.Textures.Count);
        var image = Assert.Single(doc.Textures, texture => texture.NativeChecksum == boardTexture);
        using var deck = Image.Load<Rgba32>(image.PngBytes!);
        var gray = (byte)expectedGray;
        // Both retail palette entries are opaque after BGR555 quantization and PNG material conversion.
        Assert.Equal(new Rgba32(gray, gray, gray, 255), deck[10, 14]);
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(doc, body, out var scene, out var reason, token), reason);
        // Every whole frame, the last included, is held for one 30 Hz tick.
        Assert.Equal(frames / 30f, Assert.Single(scene.Animations).DurationSeconds);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, ThpsPsxRoster.SelectTick, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        var head = Assert.Single(doc.Skeletons).Bones.FindIndex(b => b.Name.EndsWith("_head", StringComparison.OrdinalIgnoreCase));
        Assert.InRange(head, 0, 18);
        var forward = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[head]));
        Assert.True(PsxSkaterPortrait.TryFrame(pose, bounds, 1, out var portrait, token));
        Assert.True(Vector3.Dot(-portrait.Pose.Forward, forward) > .9f);
        var opening = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token);
        Assert.NotNull(opening);
        Assert.True(Vector3.Dot(-opening.Forward, Vector3.Normalize(new(forward.X, 0, forward.Z))) > .95f);

        // The games share several model names and the frame counts of their first two slots.
        // A THPS2 bank must not be accepted as Bam's THPS3 source, or vice versa.
        var model = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(model);
        Assert.Null(ThpsPsxSkaterPose.TryRead(source, model, row with { Game = ThpsPsxRoster.Release.Thps2 }, token));
    }

    private string FindExecutable()
    {
        var path = paths.FindSampleFile(Build, ThpsPsxRoster.Thps3ExecutableName);
        Assert.SkipWhen(path is null, "The original US THPS3 PlayStation release is unavailable.");
        return path;
    }
}
