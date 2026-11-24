// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models.Inspection;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class PsxCharacterBankInspectionTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailTonyHawkReportsTheRigNativeSlotCensusAndBothWriterRefusals()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "hawk.psx");
        Assert.SkipWhen(path == null, "The retail THPS1 PlayStation disc is unavailable.");
        var result = await MeshInspection.InspectAsync(path!, TestContext.Current.CancellationToken);
        Assert.Equal(ModelInfoStatus.Completed, result.Status);
        Assert.Equal(1, result.ExitCode);
        Assert.NotNull(result.Document);
        Assert.True(result.Document.HasSkeleton);
        Assert.Equal(383, result.Document.Vertices);
        Assert.Equal(318, result.Document.Faces);
        Assert.Equal(11, result.Document.Textures.Count);
        Assert.Equal(0, result.Document.NumAnimations);
        Assert.NotNull(result.Coverage);
        Assert.Equal(78, result.Coverage.Elements.Count(e => e.Kind == "psx.animation-slot"));
        Assert.Contains("78 native animation slots", result.Coverage.CensusEvidence);
        Assert.NotEmpty(result.Document.MaterialPreparationRequirements);
        Assert.All(result.Document.MaterialPreparationRequirements,
            row => Assert.Equal("nmt.psx.character-packets", row.Requirement.Code));
        Assert.Equal(2, result.Writers.Count);
        Assert.All(result.Writers, writer =>
        {
            Assert.Null(writer.Fidelity);
            Assert.NotNull(writer.Failure);
            Assert.Contains("nmt.psx.character-packets", writer.Failure, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ACharacterSlotCannotReadIntoTheFollowingHierarchy()
    {
        var data = Tags();
        var at = 0;
        Assert.Equal(1, PsxCharacterBankLayout.Read(data, ref at, data.Length, 3, 3, default).SlotCount);
        Assert.Equal(data.Length, at);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 16); // Exactly the end of this bank.
        Assert.Throws<InvalidDataException>(() => Read(data));
    }

    [Fact]
    public void AParentCycleCannotQualifyACharacter()
    {
        var data = Tags();
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 2); // 1 -> 2 -> 1, root 0 is separate.
        Assert.Throws<InvalidDataException>(() => Read(data));
    }

    private static void Read(byte[] data)
    {
        var at = 0;
        PsxCharacterBankLayout.Read(data, ref at, data.Length, 3, 3, default);
    }

    private static byte[] Tags()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(PsxMeshFile.HierChunkV2Tag);
        writer.Write(16);
        writer.Write(1);
        writer.Write(12);
        writer.Write((ushort)29);
        writer.Write((ushort)0);
        writer.Write(0u);
        writer.Write(0x52454948u);
        writer.Write(8);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        return stream.ToArray();
    }
}
