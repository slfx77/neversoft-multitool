// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspProject8LevelNodesTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const uint MarseillesObject = 0xF1898436;

    [CorpusFact]
    public void MarseillesStartsItsDirectGeometryAtTheAuthoredTransform()
    {
        var qb = ReadMarseilles();
        var token = TestContext.Current.CancellationToken;
        using var member = new MemoryStream(qb.Length + 1);
        member.WriteByte(0xCC);
        member.Write(qb);
        member.Position = 1;
        var nodes = PspProject8LevelNodes.Read(member, "z_ms", token);
        Assert.True(member.CanRead);
        Assert.Equal(member.Length, member.Position);
        Assert.True(nodes.TryGetValue(MarseillesObject, out var placed));
        Assert.Null(placed.SourceName);
        var pos = new Vector3(-2237.9272f, 52.880432f, -7642.567f);
        Assert.Equal(pos, placed.Position);
        Assert.Equal(Vector3.Zero, placed.AnglesRadians);
        Assert.Equal(Matrix4x4.CreateTranslation(pos), placed.LocalToWorld);
        Assert.Empty(PspProject8LevelNodes.Read(qb, "another_park", token));
    }

    [CorpusTheory]
    [InlineData("repeatedName")]
    [InlineData("rotated")]
    [InlineData("template")]
    [InlineData("conditionalMode")]
    [InlineData("missingStartup")]
    public void AmbiguousOrUnqualifiedAuthoredStateIsOmitted(string change)
    {
        var qb = ReadMarseilles();
        switch (change)
        {
            // The next node is a different class; it still owns its original name.
            case "repeatedName":
                Replace(0x294F4, 0x453971B0, MarseillesObject);
                break;
            case "rotated":
                Replace(0x29468, 0, BitConverter.SingleToUInt32Bits(0.25f));
                break;
            case "missingStartup":
                Replace(0x2949C, Key.HashLower("CreatedAtStart"), Key.HashLower("Unset"));
                break;
            case "template":
            case "conditionalMode":
                // Add a bare template/mode key alongside the original CreatedAtStart flag.
                Replace(0x294D4, 0x300, 0x1B00);
                Replace(0x294D8, Key.HashLower("lod_dist2"), 0);
                Replace(0x294DC, 9999, Key.HashLower(change == "template" ? "compressed_node" : "AbsentInNetGames"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
        var nodes = PspProject8LevelNodes.Read(qb, "z_ms", TestContext.Current.CancellationToken);
        Assert.False(nodes.ContainsKey(MarseillesObject));

        void Replace(int offset, uint original, uint modified)
        {
            Assert.Equal(original, BinaryPrimitives.ReadUInt32LittleEndian(qb.AsSpan(offset)));
            BinaryPrimitives.WriteUInt32LittleEndian(qb.AsSpan(offset), modified);
        }
    }

    [Fact]
    public void CursorRejectsAnIncorrectDeclaredSizeBeforeDecodingAnUnknownSection()
    {
        byte[] signature = Convert.FromHexString("1C0802041004080C0C0802041402040C10100C00");
        var bytes = new byte[52];
        signature.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 48);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), uint.MaxValue);
        using var member = new MemoryStream(bytes, writable: false);
        Assert.Empty(PspProject8LevelNodes.Read(member, "z_ms", TestContext.Current.CancellationToken));
        Assert.Equal(0, member.Position);
    }

    [Fact]
    public void LegacyBytecodeIsOutsideTheProject8RouteAndCancellationPropagates()
    {
        Assert.Empty(PspProject8LevelNodes.Read([0], "z_ms", TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            PspProject8LevelNodes.Read([], "z_ms", new CancellationToken(canceled: true)));
    }

    private byte[] ReadMarseilles()
    {
        var level = paths.FindSampleFile(Retail, "z_ms.psp_level");
        Assert.SkipWhen(level is null, "Retail PSP Marseilles is unavailable.");
        var qb = Path.Combine(Path.GetDirectoryName(level)!, "z_ms.pak", "worlds", "worldzones", "z_ms", "z_ms.qb.psp");
        Assert.SkipWhen(!File.Exists(qb), "The retail Marseilles node QB is unavailable.");
        return File.ReadAllBytes(qb);
    }
}
