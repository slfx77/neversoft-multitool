using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Detection;

/// <summary>
///     <see cref="MeshTypeDetector.GetProbeByteBudget" /> promises that reading
///     only that many header bytes reaches the SAME verdict as reading the whole
///     file. Nothing pinned that promise, and it was false: the Xbox-scene family
///     was budgeted 48 bytes while its own ladder needs far more —
///     <c>NgcSceneFile.IsNgcScene</c> refuses any buffer shorter than its 64-byte
///     header, and <c>ThawSceneFile.IsThawScene</c> has to reach the 0xBABEFACE
///     sentinel that sits past the entire material list. Every GameCube and THAW
///     PC scene therefore failed name-then-content detection and was reported
///     "Unsupported version", while the GUI scanner — which runs its own
///     whole-buffer check instead of coming through the detector — kept working.
///     That divergence is exactly what let it go unnoticed.
/// </summary>
public class MeshProbeByteBudgetTests(TestPaths paths)
{
    private static readonly string[] ModelPatterns = ["*.skin.ngc", "*.mdl.ngc", "*.scn.ngc"];

    private const string ThawGameCube =
        "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";

    /// <summary>
    ///     Scene files whose format is decided by content, one per affected
    ///     platform family, so a regression names the platform it broke.
    /// </summary>
    public static TheoryData<string, string> SceneSamples()
    {
        return new TheoryData<string, string>
        {
            { "Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "BA94BD41.skin.ngc" },
            { "Tony Hawk's American Wasteland (2006-3-1, PC - Final)", "arrow.mdl.wpc" }
        };
    }

    /// <summary>
    ///     The budget is only meaningful relative to what the predicates read, so
    ///     assert the structural minimum directly: a GameCube scene is recognised
    ///     by a sentinel inside a 64-byte header, so a smaller budget cannot see
    ///     it no matter what the file contains.
    /// </summary>
    [Theory]
    [InlineData("a.skin.ngc")]
    [InlineData("a.mdl.ngc")]
    [InlineData("a.scn.ngc")]
    [InlineData("a.skin.wpc")]
    [InlineData("a.mdl.wpc")]
    [InlineData("a.skin.xbx")]
    [InlineData("a.mdl.xbx")]
    public void XboxSceneBudget_CoversTheHeaderItsOwnLadderReads(string fileName)
    {
        // 64 = NgcSceneFile's header size, the largest fixed-offset read in the
        // ladder. The THAW branch needs more still (material-list dependent),
        // which is why the corpus test below compares against the whole file.
        Assert.True(MeshTypeDetector.GetProbeByteBudget(fileName) >= 64,
            $"{fileName}: budget {MeshTypeDetector.GetProbeByteBudget(fileName)} " +
            "cannot reach the GameCube sentinel at offset 0x2C");
    }

    [Theory]
    [InlineData("a.skin.ngc")]
    [InlineData("a.mdl.ngc")]
    [InlineData("a.scn.ngc")]
    public void NgcSceneBudget_CoversTheCompletePayloadNeededToDistinguishGxLayouts(string fileName)
    {
        Assert.Equal(int.MaxValue, MeshTypeDetector.GetProbeByteBudget(fileName));
    }

    /// <summary>The last permitted owner record must distinguish a genuine THAW skin from a precompiled VIF skin.</summary>
    /// <param name="foreignOwner">Whether the final record belongs to an object absent from the declared object table.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ps2SceneBudget_ValidatesTheCompleteOwnerTableBeforeChoosingDecoder(bool foreignOwner)
    {
        const int objectCount = 20;
        const int entryCount = 500;
        var data = new byte[64 * 1024];
        BinaryPrimitives.WriteUInt32LittleEndian(data, objectCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), entryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), checked((uint)data.Length - 16));
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(28), 1f);
        for (var index = 0; index < objectCount; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32 + index * 8), checked((uint)index + 1));
        }

        var lastOwnerOffset = checked(32 + objectCount * 8 + (entryCount - 1) * 64 + 44);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(lastOwnerOffset), foreignOwner ? 0xDEADBEEFu : 1u);
        // These words are outside the owner fields and are the ordinary
        // precompiled-skin FLUSH/DIRECT witness, not a forced parser choice.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4096), 0x11000000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4100), 0x50000001);
        CompiledSkins.WithSection(data);

        var budget = MeshTypeDetector.GetProbeByteBudget("character.skin.ps2");
        Assert.InRange(budget, checked(lastOwnerOffset + 4), data.Length - 1);
        var prefix = MeshTypeDetector.DetectFromBytes("character.skin.ps2", data[..budget], data.Length);
        var complete = MeshTypeDetector.DetectFromBytes("character.skin.ps2", data, data.Length);

        Assert.True(prefix.IsSupported, prefix.UnsupportedReason);
        Assert.Equal(MeshFileKind.Ps2Scene, prefix.Kind);
        Assert.Equal(foreignOwner ? Ps2SceneSubFormat.PakSkin : Ps2SceneSubFormat.ThawSkin, prefix.Ps2SubFormat);
        Assert.Equal(complete, prefix);
    }

    [Theory]
    [InlineData("large.skin")]
    [InlineData("large.mdl")]
    public void BareNgcScene_LargerThanTheNormalProbeBudget_IsReadCompletely(string fileName)
    {
        var budget = MeshTypeDetector.GetProbeByteBudget(fileName);
        var length = checked(budget + 64);
        var data = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(0x0C), checked((uint)(length - 64)));
        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(0x2C), 0xAAFFEEFF);

        var path = Path.Combine(Path.GetTempPath(), $"nmt-bare-ngc-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        try
        {
            File.WriteAllBytes(path, data);

            var prefix = data[..budget];
            var prefixRoute = MeshTypeDetector.DetectFromBytes(fileName, prefix, data.Length);
            Assert.False(prefixRoute.IsSupported);

            var pathRoute = MeshTypeDetector.Detect(path);
            Assert.True(pathRoute.IsSupported, pathRoute.UnsupportedReason);
            Assert.Equal(MeshFileKind.XbxScene, pathRoute.Kind);
            Assert.Equal("GameCube Scene (THAW layout)", pathRoute.DisplayFormat);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A THAW PC zone's level model states a material list longer than the probe, and is read whole.</summary>
    [Theory]
    [InlineData("level.mdl.wpc")]
    [InlineData("level.mdl")]
    public void ThawPcScene_WhoseMaterialListPassesTheProbeBudget_IsReadCompletely(string fileName)
    {
        var budget = MeshTypeDetector.GetProbeByteBudget(fileName);
        var materials = checked(budget + 1024);
        var data = new byte[checked(0x20 + materials + 16)];
        for (var offset = 4; offset < 0x20; offset += 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), 0xFAAABACA);
        }

        data[0x20] = 2;
        data[0x21] = 16;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x24), materials);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20 + materials), 0xBABEFACE);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20 + materials + 10), 0xAC);
        var path = Path.Combine(Path.GetTempPath(), $"nmt-thaw-pc-{Guid.NewGuid():N}-{fileName}");
        try
        {
            File.WriteAllBytes(path, data);

            Assert.False(MeshTypeDetector.DetectFromBytes(fileName, data[..budget], data.Length).IsSupported);
            var route = MeshTypeDetector.Detect(path);
            Assert.True(route.IsSupported, route.UnsupportedReason);
            Assert.Equal(MeshFileKind.XbxScene, route.Kind);
            Assert.Equal("THAW Scene", route.DisplayFormat);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    ///     The actual promise: budgeted detection must agree with whole-file
    ///     detection. This is the check the docstring claimed existed.
    /// </summary>
    [CorpusTheory]
    [MemberData(nameof(SceneSamples))]
    public void BudgetedDetection_AgreesWithWholeFileDetection(string build, string fileName)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path == null, $"{build}/{fileName} not present");

        var budgeted = MeshTypeDetector.Detect(path);
        var whole = MeshTypeDetector.DetectFromBytes(
            Path.GetFileName(path), File.ReadAllBytes(path), new FileInfo(path).Length);

        Assert.Equal(whole.Kind, budgeted.Kind);
        Assert.Equal(whole.DisplayFormat, budgeted.DisplayFormat);
        Assert.True(budgeted.IsSupported,
            $"{fileName} routed as unsupported: {budgeted.UnsupportedReason}");
    }

    [CorpusFact]
    public void ThawGameCube_AllScenePayloadsPassTheCompleteLayoutGate()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = FindNgcScenes(ThawGameCube);
        Assert.Equal(4242, files.Length);

        Assert.All(files, file =>
        {
            var route = MeshTypeDetector.Detect(file);
            Assert.True(route.IsSupported, $"{file}: {route.UnsupportedReason}");
            Assert.Equal(MeshFileKind.XbxScene, route.Kind);
            Assert.Equal("GameCube Scene (THAW layout)", route.DisplayFormat);
        });
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)", 392, 382)]
    [InlineData("Tony Hawk's Proving Ground (2007-10-16, Wii - Final)", 1199, 1165)]
    public void WiiSentinelScenes_RouteThroughTheirValidatedGxLayout(
        string build,
        int expectedFiles,
        int expectedWiiLayout)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = FindNgcScenes(build);
        Assert.Equal(expectedFiles, files.Length);

        var wiiLayoutCount = 0;
        foreach (var file in files)
        {
            var route = MeshTypeDetector.Detect(file);
            Assert.True(route.IsSupported, $"{file}: {route.UnsupportedReason}");
            Assert.Equal(MeshFileKind.XbxScene, route.Kind);
            if (route.DisplayFormat == "Wii Scene (GX layout)")
            {
                wiiLayoutCount++;
            }
            else
            {
                Assert.Equal("GameCube Scene (THAW layout)", route.DisplayFormat);
            }
        }

        Assert.Equal(expectedWiiLayout, wiiLayoutCount);
    }

    private string[] FindNgcScenes(string build)
    {
        return ModelPatterns
            .SelectMany(pattern => paths.FindSampleFiles(build, pattern))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static file => file, StringComparer.Ordinal)
            .ToArray();
    }
}
