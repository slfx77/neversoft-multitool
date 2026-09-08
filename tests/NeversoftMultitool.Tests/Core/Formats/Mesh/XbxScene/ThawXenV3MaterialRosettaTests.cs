using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Cross-platform oracle for the bounded THAW Xen v3 material projection.
///     The Windows reader is structurally unrelated and therefore confirms only
///     the fields compared here; known blend/name/draw/base-flag disagreements
///     are deliberately absent from the contract.
/// </summary>
public sealed class ThawXenV3MaterialRosettaTests(TestPaths paths)
{
    private const string ThawX360 =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";

    private const string ThawPc =
        "Tony Hawk's American Wasteland (2006-2-6, PC - Final)";

    [CorpusFact]
    public void AllLooseWindowsTwinsAgreeOnProvenMaterialFields()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var xenRoot = Path.Combine(paths.SampleBuildsDir!, ThawX360, "data");
        var pcRoot = Path.Combine(
            paths.SampleBuildsDir!, ThawPc, "Installed", "program files",
            "Aspyr Media, Inc", "THAW", "Game", "data");
        Assert.SkipWhen(!Directory.Exists(xenRoot) || !Directory.Exists(pcRoot),
            "THAW X360/Windows loose material twins are unavailable");

        static string RelativeKey(string root, string path)
        {
            return Path.GetRelativePath(root, path).Replace('\\', '/');
        }

        var pcFiles = Directory.EnumerateFiles(
                pcRoot, "*.skin.wpc", SearchOption.AllDirectories)
            .ToDictionary(path => RelativeKey(pcRoot, path),
                StringComparer.OrdinalIgnoreCase);
        var xenFiles = Directory.EnumerateFiles(
                xenRoot, "*.skin.xen", SearchOption.AllDirectories)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(334, xenFiles.Length);

        var pairedFiles = 0;
        var comparedMaterials = 0;
        foreach (var xenPath in xenFiles)
        {
            var relative = RelativeKey(xenRoot, xenPath);
            var pcRelative = relative[..^".skin.xen".Length] + ".skin.wpc";
            Assert.True(pcFiles.TryGetValue(pcRelative, out var pcPath),
                $"Missing Windows twin for {relative}");

            var xen = NextGenSceneFile.ParseThawXenSkin(
                Path.GetFileName(xenPath), File.ReadAllBytes(xenPath));
            var pcBytes = File.ReadAllBytes(pcPath!);
            var pc = ThawSceneFile.Parse(pcBytes);
            var pcByChecksum = pc.Materials.ToDictionary(static material => material.Checksum);
            Assert.Equal(pc.Materials.Length, xen.Materials.Length);

            foreach (var xenMaterial in xen.Materials)
            {
                Assert.True(pcByChecksum.TryGetValue(xenMaterial.Checksum, out var pcMaterial),
                    $"{relative}: missing Windows material 0x{xenMaterial.Checksum:X8}");
                var source = Assert.IsType<ThawXenV3MaterialInfo>(xenMaterial.ThawXenV3);
                var projected = source.SourcePasses
                    .Where(static pass => pass.IsColorPass)
                    .ToArray();
                Assert.Equal(pcMaterial!.Passes.Length, projected.Length);
                Assert.Equal(pcMaterial.SingleSided, xenMaterial.SingleSided);
                // The Xen byte proves only whether the effective threshold is
                // nonzero; Windows's separate use-cutoff flag can stay set at a
                // zero threshold, which is not a distinct portable render state.
                Assert.Equal(pcMaterial.AlphaCutoff > 0, source.CutoffEnabled);

                for (var passIndex = 0; passIndex < projected.Length; passIndex++)
                {
                    var xenPass = projected[passIndex];
                    var pcPass = pcMaterial.Passes[passIndex];
                    Assert.Equal(pcPass.TextureChecksum, xenPass.TextureChecksum);
                    Assert.Equal(BitConverter.SingleToUInt32Bits(pcPass.Color.X),
                        xenPass.ColorXBits);
                    Assert.Equal(BitConverter.SingleToUInt32Bits(pcPass.Color.Y),
                        xenPass.ColorYBits);
                    Assert.Equal(BitConverter.SingleToUInt32Bits(pcPass.Color.Z),
                        xenPass.ColorZBits);
                    Assert.Equal(BitConverter.SingleToUInt32Bits(pcPass.ColorW),
                        xenPass.ColorWBits);
                    Assert.Equal(pcPass.UAddressing,
                        ThawSceneMeshSupport.ConvertThawAddressMode(
                            xenPass.RawAddressingWord & 0xFFFF));
                    Assert.Equal(pcPass.VAddressing,
                        ThawSceneMeshSupport.ConvertThawAddressMode(
                            xenPass.RawAddressingWord >> 16));
                }

                comparedMaterials++;
            }

            pairedFiles++;
        }

        Assert.Equal(334, pairedFiles);
        Assert.Equal(1_114, comparedMaterials);
    }
}