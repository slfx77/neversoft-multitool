// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Detection;

public sealed class NextGenSceneHeaderTests(TestPaths paths)
{
    [Theory]
    [InlineData("park.scn.mdl.xen", "valid", true)]
    [InlineData("park.scn.ps3", "valid", true)]
    [InlineData("park.txt", "valid", false)]
    [InlineData("park.scn.mdl.xen", "bad-sentinel", false)]
    [InlineData("park.scn.mdl.xen", "wrong-endian", false)]
    [InlineData("park.scn.mdl.xen", "bad-marker", false)]
    [InlineData("park.scn.mdl.xen", "truncated-marker", false)]
    [InlineData("park.scn.mdl.xen", "negative-pad", false)]
    [InlineData("park.scn.mdl.xen", "pad-at-end", false)]
    [InlineData("park.scn.mdl.xen", "oversized-table", false)]
    public void FileAndByteRoutesAgreeBeyondThePrefixBudget(string name, string variant, bool supported)
    {
        const int size = 456 * 1024;
        const int marker = 0x20 + size;
        var bytes = new byte[variant == "truncated-marker" ? marker + 7 : marker + 41];
        for (var offset = 4; offset < 0x20; offset += 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), 0xFAAABACA);
        }
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0x24), variant == "oversized-table" ? int.MaxValue : size);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(marker), variant == "bad-marker" ? 0u : 0xBABEFACEu);
        if (variant != "truncated-marker")
        {
            var pad = variant switch { "negative-pad" => -1, "pad-at-end" => 33, _ => 32 };
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(marker + 4), pad);
        }
        if (variant == "bad-sentinel")
        {
            bytes[16] = 0;
        }
        if (variant == "wrong-endian")
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x24), size);
        }
        var directory = Directory.CreateTempSubdirectory("nmt-scene-header-");
        try
        {
            var path = Path.Combine(directory.FullName, name);
            File.WriteAllBytes(path, bytes);
            var whole = MeshTypeDetector.DetectFromBytes(name, bytes, bytes.Length);
            Assert.Equal(supported, whole.IsSupported);
            Assert.Equal(whole, MeshTypeDetector.Detect(path));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [CorpusFact]
    public void PublicFileDetectorRecognizesTheOriginalSantaMonicaMain()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var build = paths.ResolveBuildName("Tony Hawk's American Wasteland (2005-10-29, X360 - Final)");
        var path = Path.Combine(paths.SampleBuildsDir!, build, "Compressed", "Worlds", "worldZones", "Z_SM",
            "z_sm.pak", "worlds", "worldzones", "z_sm", "z_sm_sfx_01D7F000.scn.mdl.xen");
        Assert.SkipWhen(!File.Exists(path), "THAW Xbox 360 Santa Monica main unavailable");

        var route = MeshTypeDetector.Detect(path);
        Assert.True(route.IsSupported);
        Assert.Equal(MeshFileKind.XbxScene, route.Kind);
        Assert.Equal("Next-Gen Scene", route.DisplayFormat);
    }
}
