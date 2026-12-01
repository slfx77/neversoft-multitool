using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Exercises authored PSP Cut ownership through the actual mesh command and retained output boundaries.</summary>
/// <param name="testOutput">Records independent validation of the retained synthetic GLB.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class MeshCommandPspCutTests(ITestOutputHelper testOutput)
{
    private const uint SkinKey = 0x10203040;
    private const uint RigKey = 0x50607080;
    private const uint ExtCifStruct = 0x508AE2F2;
    private const uint ExtSkin = 0xFD8697E1;
    private const uint ExtSke = 0xEDD8D75F;
    private const uint ExtCam = 0x05CA1497;

    private static readonly uint FieldObjects = QbChecksum.HashLower("Objects");
    private static readonly uint FieldObjectName = QbChecksum.HashLower("ObjectName");
    private static readonly uint FieldType = QbChecksum.HashLower("Type");
    private static readonly uint FieldSkeletonName = QbChecksum.HashLower("SkeletonName");

    private static readonly uint TypeInternalSkinnedModel =
        QbChecksum.HashLower("InternalSkinnedModel");

    /// <summary>A normally returned authored skin GLB remains reported when the existing Blender writer rejects its explicit helper.</summary>
    /// <param name="verbose">Whether original complete-export status lines are requested.</param>
    /// <returns>Completion after checking actual CLI failure accounting, preserved source ownership and the independently validated weighted GLB.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_BothWithMissingHelperReportsConfirmedAuthoredSkinWithoutCompletingPair(bool verbose)
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var token = TestContext.Current.CancellationToken;
        var original = await File.ReadAllBytesAsync(cut, token);
        var output = Path.Combine(temp.Path, "output");
        var helper = Path.Combine(temp.Path, "missing-helper[fixture].exe");
        var arguments = new List<string>
        {
            cut, "--output", output, "--format", "both", "--blender-helper", helper
        };
        if (verbose)
        {
            arguments.Add("--verbose");
        }
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = MeshCommand.Create().Parse(arguments.ToArray()).Invoke());

        Assert.Equal(1, result);
        var glb = Assert.Single(Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories));
        Assert.Equal("10203040.glb", Path.GetFileName(glb));
        Assert.Empty(Directory.GetFiles(output, "*.blend", SearchOption.AllDirectories));
        var relative = Path.GetRelativePath(output, glb);
        Assert.Contains("error 10203040.skin.psp: Blender was not found at the specified path: " + helper,
            text, StringComparison.Ordinal);
        Assert.Contains("retained 10203040.skin.psp -> " + relative, text, StringComparison.Ordinal);
        Assert.Contains("Converted 0/1 authored PSP pairs (0 triangles), 1 failed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ok 10203040.skin.psp", text, StringComparison.Ordinal);
        Assert.DoesNotContain(glb, text, StringComparison.Ordinal);
        Assert.False(File.Exists(helper));

        using (var stream = new MemoryStream(await File.ReadAllBytesAsync(glb, token), writable: false))
        {
            var model = ModelRoot.ReadGLB(stream);
            Assert.Equal(1, Assert.Single(model.LogicalSkins).JointsCount);
            var primitive = Assert.Single(Assert.Single(model.LogicalMeshes).Primitives);
            Assert.Single(primitive.GetTriangleIndices());
            Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
            Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
        }
        await GbaGlbExportValidator.ValidateAsync(validator, glb, testOutput);
        Assert.Equal(original, await File.ReadAllBytesAsync(cut, token));
        using var released = new FileStream(cut, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(original.LongLength, released.Length);
    }

    [Fact]
    public void Execute_ExactPspCutExportsAuthoredPairAndReleasesArchive()
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(0, Execute(cut, output));

        var glbPath = Assert.Single(Directory.GetFiles(
            output, "*.glb", SearchOption.AllDirectories));
        var model = ModelRoot.Load(glbPath);
        Assert.Equal(1, Assert.Single(model.LogicalSkins).JointsCount);
        var primitive = Assert.Single(
            Assert.Single(model.LogicalMeshes).Primitives);
        Assert.Single(primitive.GetTriangleIndices());
        Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
        Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));

        // FileArchiveFileSystem owns an open handle while conversion runs. An
        // immediate rename catches a missing finally/dispose on Windows.
        var renamed = cut + ".renamed";
        File.Move(cut, renamed);
        File.Move(renamed, cut);
    }

    [Fact]
    public void ExplicitArchiveEntryDoesNotStartAnUnrequestedPspBatch()
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var output = Path.Combine(temp.Path, "output");

        var command = MeshCommand.Create().Parse([cut, "--entry", "10203040.skin.psp", "-o", output]);
        Assert.Empty(command.Errors);
        Assert.Equal(1, command.Invoke());
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_OwnerlessSkinDoesNotGuessTheOnlyLocalSkeleton()
    {
        using var temp = new TempDirectory();
        var cut = WriteCut(
            temp.Path,
            ".cut.psp",
            new Member(0, ExtCifStruct, BuildCif((SkinKey, null))),
            new Member(SkinKey, ExtSkin, BuildWeightedTriangle()),
            new Member(RigKey, ExtSke, BuildOneBoneCutSkeleton()));
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(1, Execute(cut, output));
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData(".cut.ps2")]
    [InlineData(".cut.xbx")]
    [InlineData(".cut")]
    [InlineData(".cut.psp.bak")]
    public void Execute_NonExactPspCutSuffixNeverEntersArchiveRoute(string suffix)
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, suffix);
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(1, Execute(cut, output));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_DirectoryWalkDoesNotTurnIntoGenericCutEnumeration()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        _ = WriteAuthoredCut(input, ".cut.psp");
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(0, Execute(input, output));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_CameraOnlyPspCutIsClearNoWorkWithoutOutput()
    {
        using var temp = new TempDirectory();
        var cut = WriteCut(
            temp.Path,
            ".cut.psp",
            new Member(0, ExtCam, [0]));
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(1, Execute(cut, output));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_MalformedPspCutFailsWithoutOutput()
    {
        using var temp = new TempDirectory();
        var cut = Path.Combine(temp.Path, "malformed.cut.psp");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(cut, "NOPE"u8.ToArray());

        Assert.Equal(1, Execute(cut, output));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_PspCutRejectsExternalSkeletonOverride()
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var externalSkeleton = Path.Combine(temp.Path, "external.ske");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(externalSkeleton, BuildOneBoneCutSkeleton());

        Assert.Equal(1, Execute(cut, output, externalSkeleton));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_PspCutRejectsNonUnitScaleBeforeOutput()
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(1, Execute(cut, output, coordinateScale: 2f));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_PreCancelledPspCutPropagatesWithoutOutput()
    {
        using var temp = new TempDirectory();
        var cut = WriteAuthoredCut(temp.Path, ".cut.psp");
        var output = Path.Combine(temp.Path, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => Execute(
            cut,
            output,
            cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));
    }

    private static int Execute(
        string input,
        string output,
        string? skeletonPath = null,
        float coordinateScale = 1f,
        CancellationToken? cancellationToken = null)
    {
        return MeshCommand.Execute(
            input,
            output,
            null,
            skeletonPath,
            null,
            null,
            null,
            coordinateScale,
            WorldzoneTimeOfDay.All,
            null,
            true,
            MeshOutputFormat.Glb,
            null,
            MeshAnimationExportOptions.None,
            cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private static string WriteAuthoredCut(string directory, string suffix)
    {
        return WriteCut(
            directory,
            suffix,
            new Member(0, ExtCifStruct, BuildCif((SkinKey, RigKey))),
            new Member(SkinKey, ExtSkin, BuildWeightedTriangle()),
            new Member(RigKey, ExtSke, BuildOneBoneCutSkeleton()));
    }

    private static byte[] BuildCif(params (uint ObjectName, uint? SkeletonName)[] objects)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)12); // ESymbolType ARRAY
        writer.Write(FieldObjects);
        writer.Write((byte)10); // homogeneous STRUCTURE elements
        writer.Write(checked((ushort)objects.Length));
        foreach (var (objectName, skeletonName) in objects)
        {
            WriteName(writer, FieldObjectName, objectName);
            WriteName(writer, FieldType, TypeInternalSkinnedModel);
            if (skeletonName is { } skeleton)
            {
                WriteName(writer, FieldSkeletonName, skeleton);
            }

            writer.Write((byte)0); // object struct terminator
        }

        writer.Write((byte)0); // root struct terminator
        return stream.ToArray();
    }

    private static void WriteName(BinaryWriter writer, uint field, uint value)
    {
        writer.Write((byte)13); // ESymbolType NAME
        writer.Write(field);
        writer.Write(value);
    }

    private static byte[] BuildWeightedTriangle()
    {
        const int displayListOffset = 0x60;
        const int displayListSize = 6 * sizeof(uint);
        const int vertexBufferOffset = displayListOffset + displayListSize;
        const int vertexStride = 18;
        const int vertexBufferSize = 56;
        var data = new byte[vertexBufferOffset + vertexBufferSize];

        BinaryPrimitives.WriteUInt32LittleEndian(data, PspGeMeshFile.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x08), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x14), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x18), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(0x20), checked(vertexBufferOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(0x24), checked(vertexBufferSize));
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(0x2C), checked(displayListOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(0x30), checked(displayListSize));

        WriteCommand(data, displayListOffset, 0x2A, 0); // BONEMATRIXNUMBER 0
        WriteCommand(data, displayListOffset + 4, 0x0A, 0); // CALL bone zero
        WriteCommand(data, displayListOffset + 8, 0x12, 0x033A); // one u8 weight
        WriteCommand(data, displayListOffset + 12, 0x04, (3u << 16) | 3u);
        WriteCommand(data, displayListOffset + 16, 0xFF, 0);
        WriteCommand(data, displayListOffset + 20, 0x0B, 0);

        WriteWeightedVertex(data, vertexBufferOffset, 0, 0, 0);
        WriteWeightedVertex(data, vertexBufferOffset + vertexStride, 16, 0, 0);
        WriteWeightedVertex(data, vertexBufferOffset + vertexStride * 2, 0, 0, 16);
        return data;
    }

    private static void WriteWeightedVertex(
        byte[] data,
        int offset,
        short x,
        short y,
        short z)
    {
        data[offset] = 248;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 6), 0xFFFF);
        data[offset + 8] = 0;
        data[offset + 9] = 0;
        data[offset + 10] = 127;
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 12), x);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 14), y);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 16), z);
    }

    private static void WriteCommand(byte[] data, int offset, byte command, uint argument)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(offset),
            ((uint)command << 24) | (argument & 0x00FFFFFF));
    }

    private static byte[] BuildOneBoneCutSkeleton()
    {
        const uint root = 0x11223344;
        var data = new byte[12 + 44];
        BitConverter.GetBytes(2).CopyTo(data, 0);
        BitConverter.GetBytes(0).CopyTo(data, 4);
        BitConverter.GetBytes(1).CopyTo(data, 8);
        BitConverter.GetBytes(root).CopyTo(data, 12);
        BitConverter.GetBytes(0u).CopyTo(data, 16);
        BitConverter.GetBytes(root).CopyTo(data, 20);
        BitConverter.GetBytes(1f).CopyTo(data, 36);
        return data;
    }

    private static string WriteCut(
        string directory,
        string suffix,
        params Member[] members)
    {
        var path = Path.Combine(directory, "fixture" + suffix);
        var dataOffset = checked(8 + members.Length * 16);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            writer.Write(1u);
            writer.Write(members.Length);
            var offset = dataOffset;
            foreach (var member in members)
            {
                writer.Write(offset);
                writer.Write(member.Payload.Length);
                writer.Write(member.NameChecksum);
                writer.Write(member.ExtensionChecksum);
                offset = checked(offset + member.Payload.Length);
            }

            foreach (var member in members)
            {
                writer.Write(member.Payload);
            }
        }

        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    private sealed record Member(
        uint NameChecksum,
        uint ExtensionChecksum,
        byte[] Payload);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"nmt-mesh-psp-cut-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
