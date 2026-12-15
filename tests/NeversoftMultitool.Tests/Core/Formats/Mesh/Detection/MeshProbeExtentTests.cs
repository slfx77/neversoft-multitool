// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Detection;

/// <summary>Preserves full-size THAW PS2 header precedence when a physical probe contains an ordinary bounded prefix.</summary>
public sealed class MeshProbeExtentTests
{
    [Theory]
    [InlineData("zone.nav.PS2", false)]
    [InlineData("zone.nav.nav.ngc", true)]
    public void NavigationProbeNeedsOnlyTheFixedHeaderAndChecksThePhysicalExtent(string name, bool bigEndian)
    {
        Assert.Equal(32, MeshTypeDetector.GetProbeByteBudget(name));
        var header = new byte[32];
        uint[] words = [32, 3, 80, 96, 112, 1, 120, 0];
        for (var i = 0; i < words.Length; i++)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(i * sizeof(uint)), words[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(i * sizeof(uint)), words[i]);
            }
        }

        var route = MeshTypeDetector.DetectFromBytes(name, header, 154);
        Assert.Equal(MeshFileKind.Navigation, route.Kind);
        Assert.False(route.RequiresContentProbe);
        Assert.False(MeshTypeDetector.DetectFromBytes(name, header, 150).IsSupported);
        header[^1] = 1;
        Assert.False(MeshTypeDetector.DetectFromBytes(name, header, 154).IsSupported);
    }

    /// <summary>A header valid against the actual extent must remain THAW even when its shorter prefix independently resembles PAK VIF data.</summary>
    /// <param name="name">The original ambiguous bare skin or model name.</param>
    /// <returns>Completion after the generated physical file uses the same full-size-aware route.</returns>
    [Theory]
    [InlineData("large.skin")]
    [InlineData("large.mdl")]
    public async Task PrefixAndPhysicalDetectionRetainTheCompleteThawHeader(string name)
    {
        var data = LargeThawWithVif(name);
        var prefix = data[..MeshTypeDetector.GetProbeByteBudget(name)];
        Assert.True(ThawPs2SkinFile.IsPakSkin(prefix));
        Assert.True(ThawPs2SkinFile.IsThawPs2Skin(prefix, data.LongLength));
        Assert.False(ThawPs2SkinFile.IsPakSkin(data));

        var complete = MeshTypeDetector.DetectFromBytes(name, data, data.LongLength);
        var partial = MeshTypeDetector.DetectFromBytes(name, prefix, data.LongLength);

        Assert.True(complete.IsSupported);
        Assert.Equal(MeshFileKind.Ps2Scene, complete.Kind);
        Assert.Equal(Ps2SceneSubFormat.ThawSkin, complete.Ps2SubFormat);
        Assert.Equal(complete, partial);
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, name);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        Assert.Equal(complete, MeshTypeDetector.Detect(path));
    }

    /// <summary>An oversized declared THAW extent cannot suppress the existing supported PAK VIF interpretation.</summary>
    /// <param name="name">The original ambiguous bare skin or model name.</param>
    [Theory]
    [InlineData("large.skin")]
    [InlineData("large.mdl")]
    public void InvalidDeclaredThawExtentKeepsTheExistingPakRoute(string name)
    {
        var data = LargeThawWithVif(name);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), checked((uint)(data.Length - 15)));
        var prefix = data[..MeshTypeDetector.GetProbeByteBudget(name)];
        Assert.False(ThawPs2SkinFile.IsThawPs2Skin(prefix, data.LongLength));
        Assert.True(ThawPs2SkinFile.IsPakSkin(prefix));

        var complete = MeshTypeDetector.DetectFromBytes(name, data, data.LongLength);
        var partial = MeshTypeDetector.DetectFromBytes(name, prefix, data.LongLength);

        Assert.True(complete.IsSupported);
        Assert.Equal(MeshFileKind.Ps2Scene, complete.Kind);
        Assert.Equal(Ps2SceneSubFormat.PakSkin, complete.Ps2SubFormat);
        Assert.Equal(complete, partial);
    }

    /// <summary>A present entry table with an unrelated owner remains invalid THAW and retains the existing PAK VIF fallback.</summary>
    /// <param name="name">The original ambiguous bare skin or model name.</param>
    [Theory]
    [InlineData("large.skin")]
    [InlineData("large.mdl")]
    public void InvalidThawEntryOwnerKeepsTheExistingPakRoute(string name)
    {
        var data = LargeThawWithVif(name);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32 + 8 + 44), 0xDEADBEEF);
        var prefix = data[..MeshTypeDetector.GetProbeByteBudget(name)];
        Assert.False(ThawPs2SkinFile.IsThawPs2Skin(prefix, data.LongLength));
        Assert.True(ThawPs2SkinFile.IsPakSkin(prefix));

        var complete = MeshTypeDetector.DetectFromBytes(name, data, data.LongLength);
        var partial = MeshTypeDetector.DetectFromBytes(name, prefix, data.LongLength);

        Assert.True(complete.IsSupported);
        Assert.Equal(MeshFileKind.Ps2Scene, complete.Kind);
        Assert.Equal(Ps2SceneSubFormat.PakSkin, complete.Ps2SubFormat);
        Assert.Equal(complete, partial);
    }

    /// <summary>Authors one complete THAW header and owner table followed by a literal FLUSH/DIRECT pair inside the normal probe window.</summary>
    /// <param name="name">Determines the existing 64 KiB or 256 KiB physical probe budget.</param>
    /// <returns>A generated payload whose actual extent exceeds that budget by 64 bytes.</returns>
    private static byte[] LargeThawWithVif(string name)
    {
        var data = new byte[MeshTypeDetector.GetProbeByteBudget(name) + 64];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), checked((uint)(data.Length - 16)));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x1C), BitConverter.SingleToInt32Bits(1f));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20), 0xAABBCCDD);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32 + 8 + 44), 0xAABBCCDD);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x200), 0x11000000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x204), 0x50000000);
        return CompiledSkins.WithSection(data);
    }
}
