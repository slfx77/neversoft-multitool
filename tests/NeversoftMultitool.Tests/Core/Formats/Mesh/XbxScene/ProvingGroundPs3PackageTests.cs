using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ProvingGroundPs3PackageTests(TestPaths paths)
{
    private string Cutscenes => Path.Combine(paths.SampleBuildsDir ?? "",
        "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)", "PS3_GAME", "USRDIR", "DATA", "COMPRESSED", "PS3", "CUTSCENES");

    [CorpusFact]
    public void OrdinaryRouterOpensTheOriginalArchiveEntryAndTheExpandedSkinAgainstTheSamePairedVram()
    {
        var main = Path.Combine(Cutscenes, "BAM_MUGGING_MAIN.PAK.PS3");
        var expanded = Path.Combine(Cutscenes, "BAM_MUGGING_MAIN.PAK", "cutscene.skin.ps3");
        var twin = Path.Combine(Cutscenes, "BAM_MUGGING_MAIN_VRAM.PAK.PS3");
        Assert.SkipWhen(!File.Exists(main) || !File.Exists(expanded) || !File.Exists(twin), "Retail PS3 cutscene packages unavailable");
        var backend = ArchiveAssetBackend.TryOpen(main)!;
        using var owner = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, item => item.PakTypeHash == 0x64112E85);
        Assert.Equal(0x4F07C630u, entry.PakNameChecksum);
        var selected = new ArchiveAssetSource(backend, entry);
        var sourceData = selected.ReadBytes();
        var packed = NextGenSceneAssetRouter.Parse(selected.EntryName, sourceData, selected);
        var file = new FileSystemAssetSource(expanded);
        var unpacked = NextGenSceneAssetRouter.Parse(file.EntryName, file.ReadBytes(), file);
        Assert.True(packed.IsExactLaterPs3Skin);
        Assert.Equal(XbxNativeSkinProfile.ProvingGroundPs3, packed.Scene.NativeSkinProfile);
        Assert.Equal(1892, packed.Scene.TotalTriangles);
        Assert.Equal(Assert.Single(packed.Scene.Sectors).Meshes.SelectMany(mesh => mesh.FaceIndices),
            Assert.Single(unpacked.Scene.Sectors).Meshes.SelectMany(mesh => mesh.FaceIndices));
        Assert.Equal(sourceData, selected.ReadBytes());
    }

    [CorpusFact]
    public void ReplacingTheVramEntriesParentWithAnotherSkinIsRejected()
    {
        var main = Path.Combine(Cutscenes, "BAM_MUGGING_MAIN.PAK.PS3");
        var twin = Path.Combine(Cutscenes, "BAM_MUGGING_MAIN_VRAM.PAK.PS3");
        Assert.SkipWhen(!File.Exists(main) || !File.Exists(twin), "Retail PS3 cutscene packages unavailable");
        var scratch = Directory.CreateTempSubdirectory("nmt-pg-ps3-pair-");
        try
        {
            var localMain = Path.Combine(scratch.FullName, Path.GetFileName(main));
            File.Copy(main, localMain);
            var bytes = File.ReadAllBytes(twin);
            Assert.Equal(0x777DB6D3u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x20)));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x38), 0x01234567);
            File.WriteAllBytes(Path.Combine(scratch.FullName, Path.GetFileName(twin)), bytes);
            var backend = ArchiveAssetBackend.TryOpen(localMain)!;
            using var owner = backend.FileSystem;
            var skin = new ArchiveAssetSource(backend, Assert.Single(backend.Entries, item => item.PakTypeHash == 0x64112E85));
            Assert.Throws<InvalidDataException>(() => NextGenSceneAssetRouter.Parse(skin.EntryName, skin.ReadBytes(), skin));
        }
        finally
        {
            scratch.Delete(true);
        }
    }
}
