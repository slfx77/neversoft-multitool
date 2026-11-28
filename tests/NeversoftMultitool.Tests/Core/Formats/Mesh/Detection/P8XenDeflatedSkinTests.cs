// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Detection;

public sealed class P8XenDeflatedSkinTests(TestPaths paths)
{
    private const string Name = "pro_hawk.skin.xen";

    [CorpusFact]
    public void PhysicalAndExpandedHawkHaveTheSameExactNativeDraws()
    {
        var directory = GetOriginalDirectory();
        var loose = new FileSystemAssetSource(Path.Combine(directory, "MODELS", "SKATER_PRO", Name));
        var expanded = new FileSystemAssetSource(Path.Combine(directory, "PAK", "cas_shared.pak", "Pro_Hawk.skin.xen"));
        Assert.SkipWhen(!File.Exists(expanded.FileSystemPath), "The expanded Xbox 360 profile is unavailable.");
        var stored = loose.ReadBytes();
        var plain = expanded.ReadBytes();
        Assert.False(NextGenSceneFile.IsNextGenScene(stored));
        Assert.True(NextGenSceneFile.IsNextGenScene(plain));
        var route = MeshTypeDetector.Detect(loose.FileSystemPath);
        Assert.True(route.IsSupported);
        Assert.Equal(MeshFileKind.XbxScene, route.Kind);
        Assert.Equal(route, MeshTypeDetector.DetectNested(Name, stored));

        var actual = NextGenSceneAssetRouter.TryParse(Name, stored, loose,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(actual);
        Assert.True(actual.IsExactLaterXenSkin);
        var draws = Assert.Single(actual.Scene.Sectors).Meshes;
        var expected = Assert.Single(NextGenSceneFile.ParseLaterXenSkin(Name, plain).Sectors).Meshes;
        Assert.Equal(13, draws.Length);
        Assert.Equal(7828, draws.Sum(static draw => draw.TriangleCount));
        Assert.Equal(expected.Select(static draw => draw.MaterialChecksum), draws.Select(static draw => draw.MaterialChecksum));
        Assert.All(actual.Scene.Materials, static m => Assert.NotNull(m.NextGenXen));
    }

    [CorpusFact]
    public void LargeWrapperRequiresItsExactCompressedEndAndCompleteDecodedMaterialOwner()
    {
        var directory = GetOriginalDirectory();
        var plainPath = Path.Combine(directory, "PAK", "cas_shared.pak", "Pro_Hawk.skin.xen");
        Assert.SkipWhen(!File.Exists(plainPath), "The expanded Xbox 360 profile is unavailable.");
        var data = File.ReadAllBytes(plainPath);
        var stored = Wrap(data);
        var budget = MeshTypeDetector.GetProbeByteBudget(Name);
        Assert.True(stored.Length > budget);
        var scratch = Directory.CreateTempSubdirectory("nmt-p8-xen-skin-");
        try
        {
            var file = Path.Combine(scratch.FullName, Name);
            File.WriteAllBytes(file, stored);
            Assert.True(MeshTypeDetector.Detect(file).IsSupported);
            Assert.False(MeshTypeDetector.DetectFromBytes(Name, stored[..budget], stored.Length).IsSupported);
            Assert.False(MeshTypeDetector.DetectNested("pro_hawk.mdl.xen", stored).IsSupported);
            Assert.False(MeshTypeDetector.DetectNested(Name, stored[..^1]).IsSupported);
            Assert.False(MeshTypeDetector.DetectNested(Name, [.. stored, 0]).IsSupported);

            var originalProperty = 0x20 + BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(0x30 + 0x12C));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(originalProperty), 0xBEEF0B0E);
            Assert.False(MeshTypeDetector.DetectNested(Name, Wrap(data)).IsSupported);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsExcessiveDeclaredSizeAndHonoursCancellation()
    {
        var header = new byte[0x30];
        BinaryPrimitives.WriteUInt32BigEndian(header, uint.MaxValue);
        for (var offset = 4; offset < 0x20; offset += 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(offset), 0xFAAABACA);
        }
        header[0x20] = 3;
        header[0x21] = 0x10;
        var stored = Wrap(header);
        Assert.False(MeshTypeDetector.DetectNested(Name, stored).IsSupported);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => P8XenDeflatedSkin.TryParse(Name, stored, cancellation.Token));
    }

    private string GetOriginalDirectory()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
            "DATA", "COMPRESSED");
        Assert.SkipWhen(!File.Exists(Path.Combine(root, "MODELS", "SKATER_PRO", Name)), "The retail Project 8 Xbox 360 skin is unavailable.");
        return root;
    }

    private static byte[] Wrap(byte[] data)
    {
        using var output = new MemoryStream();
        using (var encoder = new DeflateStream(output, CompressionLevel.NoCompression, leaveOpen: true))
        {
            encoder.Write(data);
        }
        return output.ToArray();
    }
}
